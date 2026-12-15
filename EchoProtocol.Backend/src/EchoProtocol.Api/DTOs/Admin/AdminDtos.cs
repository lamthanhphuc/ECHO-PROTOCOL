using EchoProtocol.Api.Enums;

namespace EchoProtocol.Api.DTOs.Admin;

public class AdminPagedQuery
{
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public sealed class AdminUsersQuery : AdminPagedQuery
{
    public bool OnlineEstimateOnly { get; set; }
    public string? Search { get; set; }
    public UserRole? Role { get; set; }
    public UserStatus? Status { get; set; }
}

public abstract class AdminTransactionQuery : AdminPagedQuery
{
    public Guid? UserId { get; set; }
    public string? Username { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
}

public sealed class AdminPaymentsQuery : AdminTransactionQuery
{
    public PaymentOrderStatus? Status { get; set; }
    public Guid? PaymentOrderId { get; set; }
    public string? ProviderTransactionId { get; set; }
    public string? DateBy { get; set; }
    public string? Provider { get; set; }
    public string? ProductReference { get; set; }
    public decimal? MinAmount { get; set; }
    public decimal? MaxAmount { get; set; }
}

public enum AdminWalletAmountDirection
{
    Credit,
    Debit,
    Unchanged
}

public sealed class AdminWalletTransactionsQuery : AdminTransactionQuery
{
    public WalletTransactionType? Type { get; set; }
    public Guid? Reference { get; set; }
    public AdminWalletAmountDirection? Direction { get; set; }
    public int? MinAmount { get; set; }
    public int? MaxAmount { get; set; }
    public int? MinBalance { get; set; }
    public int? MaxBalance { get; set; }
}

public sealed class AdminPurchasesQuery : AdminTransactionQuery
{
    public Guid? ShopItemId { get; set; }
    public string? ItemName { get; set; }
    public string? Category { get; set; }
    public int? MinPrice { get; set; }
    public int? MaxPrice { get; set; }
}

public sealed class AdminMatchesQuery : AdminPagedQuery
{
    public string? RoomCode { get; set; }
    public bool ActiveRoomOnly { get; set; }
    public bool LiveOnly { get; set; }
    public Guid? MatchId { get; set; }
    public Guid? RoomInstanceId { get; set; }
    public Guid? UserId { get; set; }
    public MatchAuthorityStatus? Status { get; set; }
    public bool FlaggedOnly { get; set; }
    public string? ReportScope { get; set; }
    public string? OperationState { get; set; }
    public DateTimeOffset? ObservedAtUtc { get; set; }
    public bool MissingResultOnly { get; set; }
    public string? Maps { get; set; }
    public string? Difficulties { get; set; }
    public string? PlayerCounts { get; set; }
    public string? Statuses { get; set; }
    public string? Outcomes { get; set; }
    public DateTime? StartedFrom { get; set; }
    public DateTime? StartedTo { get; set; }
    public DateTime? EndedFrom { get; set; }
    public DateTime? EndedTo { get; set; }
}

public sealed record AdminDashboardRoom(Guid RoomInstanceId, string FusionSessionName, string HostUsername,
    Guid? CurrentMatchId, DateTime CreatedAtUtc, DateTime LeaseExpiresAtUtc, DateTime? ActivatedAtUtc,
    DateTime? ClosedAtUtc, bool MatchInProgress, bool AdminCloseRequested, DateTime? HostExecutedAtUtc);

public sealed record AdminDashboardResponse(DateTime ObservedAtUtc, int OnlinePlayersEstimate,
    int ActiveRooms, int ActiveMatches, int RegisteredPlayers, IReadOnlyList<AdminDashboardRoom> RecentRooms,
    AdminProfileProcessingSummary ProfileProcessing, AdminDashboardActivity? Activity = null);

public sealed record AdminDashboardActivity(DateTime FromUtc, int Players, int Started, int WithResult, int MissingResult,
    int InProgress, int Expired, int Unclassified);

public sealed record AdminProfileProcessingSummary(int Pending, int Processing, int ExpiredLeases, int Failed);

public sealed class AdminProfileJobsQuery : AdminPagedQuery
{
    public string? Status { get; set; }
    public string? Reason { get; set; }
    public int? MinAttempts { get; set; }
}

public sealed record AdminProfileJobResponse(Guid MatchId, string? RoomCode, string? MapId,
    DateTime? EndedAtUtc, bool HasMatch, string Status, int Attempts, string LastError);

public sealed record AdminProfileJobsResponse(IReadOnlyList<AdminProfileJobResponse> Items,
    int Page, int TotalPages, int TotalItems, IReadOnlyList<string> Reasons);

public sealed class AdminMatchResponse
{
    public Guid MatchId { get; init; }
    public Guid? RoomSessionId { get; init; }
    public string? FusionSessionName { get; init; }
    public Guid HostUserId { get; init; }
    public string HostUsername { get; init; } = string.Empty;
    public string? BalanceSource { get; init; }
    public string? BalanceVersion { get; init; }
    public string? SalvageRulesVersion { get; init; }
    public string? MapId { get; init; }
    public string? Difficulty { get; init; }
    public MatchAuthorityStatus Status { get; init; }
    public bool IsLive { get; init; }
    public bool WasStopped { get; init; }
    public MatchOutcome? Outcome { get; init; }
    public int? DurationSeconds { get; init; }
    public MatchRewardStatus? RewardStatus { get; init; }
    public int PlayerCount { get; init; }
    public int ConnectedCount { get; init; }
    public bool IsFlagged { get; init; }
    public DateTime LeaseExpiresAtUtc { get; init; }
    public DateTime? StartedAtUtc { get; init; }
    public DateTime? EndedAtUtc { get; init; }
}

public sealed class AdminMatchDetailResponse
{
    public AdminMatchResponse Match { get; init; } = null!;
    public IReadOnlyList<AdminMatchPlayerResponse> Players { get; init; } = [];
    public IReadOnlyList<AdminMatchConnectionEvent> ConnectionEvents { get; init; } = [];
    public bool MoreConnectionEvents { get; init; }
}

public sealed record AdminMatchConnectionEvent(Guid EventId, Guid UserId, string Kind, DateTime RecordedAtUtc);

public sealed class AdminMatchPlayerResponse
{
    public Guid UserId { get; init; }
    public string Username { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public int FusionActorNumber { get; init; }
    public bool Participated { get; init; }
    public bool HadGameplayDisconnect { get; init; }
    public DateTime BoundAtUtc { get; init; }
    public DateTime LastSeenAtUtc { get; init; }
    public DateTime? LastRoomSignalAtUtc { get; set; }
    public bool HasRecentRoomSignal { get; set; }
    public DateTime? DisconnectedAtUtc { get; init; }
    public DateTime? KickedAtUtc { get; init; }
}

public sealed class AdminKickPlayerRequest
{
    public Guid ActionId { get; init; }
    public string Reason { get; init; } = string.Empty;
}

public sealed class AdminGrantCreditsRequest
{
    public Guid? RequestId { get; init; }
    public int Amount { get; init; }
    public string? Reason { get; init; }
}

public sealed class AdminGrantExperienceRequest
{
    public Guid RequestId { get; init; }
    public int Amount { get; init; }
    public string? Reason { get; init; }
}

public sealed class AdminGrantCreditsResponse
{
    public Guid ActorAdminUserId { get; init; }
    public Guid UserId { get; init; }
    public Guid TransactionId { get; init; }
    public Guid Reference { get; init; }
    public int Amount { get; init; }
    public int BalanceBefore { get; init; }
    public int BalanceAfter { get; init; }
    public string Reason { get; init; } = string.Empty;
    public DateTime CreatedAtUtc { get; init; }
}
public sealed class AdminPagedResponse<T>
{
    public IReadOnlyList<T> Items { get; init; } = [];
    public int Page { get; init; }
    public int PageSize { get; init; }
    public int TotalItems { get; init; }
    public int TotalPages { get; init; }
}

public sealed class AdminUserResponse
{
    public bool? IsFlagged { get; init; }
    public bool HasRecentGameHeartbeat { get; init; }
    public DateTime? LastGameHeartbeatAtUtc { get; init; }
    public bool IsConnectedToSession { get; init; }
    public DateTime? LastSessionActivityAtUtc { get; init; }
    public Guid UserId { get; init; }
    public string Username { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public string Email { get; init; } = string.Empty;
    public UserRole Role { get; init; }
    public UserStatus Status { get; init; }
    public int? Level { get; init; }
    public int? WalletBalance { get; init; }
    public int? TotalMatches { get; init; }
    public int? TotalWins { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}

public sealed class AdminPaymentSummary
{
    public bool IsWalletTopUp { get; init; }
    public int? CreditsCredited { get; init; }
    public int? WalletCreditAmount { get; init; }
    public Guid PaymentOrderId { get; init; }
    public Guid UserId { get; init; }
    public string Username { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public string Provider { get; init; } = string.Empty;
    public string ProductReference { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string Currency { get; init; } = string.Empty;
    public PaymentOrderStatus Status { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime? PaidAtUtc { get; init; }
    public DateTime? FulfilledAtUtc { get; init; }
}

public sealed class AdminPaymentDetailResponse
{
    public AdminPaymentOrderDetail Order { get; init; } = null!;
    public AdminPaymentCheckoutSummary? Checkout { get; init; }
    public IReadOnlyList<AdminPaymentProviderEventSummary> ProviderEvents { get; init; } = [];
    public AdminPaymentFulfillmentSummary? Fulfillment { get; init; }
    public AdminWalletTransactionResponse? WalletTransaction { get; init; }
}

public sealed class AdminPaymentOrderDetail
{
    public Guid PaymentOrderId { get; init; }
    public Guid UserId { get; init; }
    public string Username { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public string Email { get; init; } = string.Empty;
    public string Provider { get; init; } = string.Empty;
    public string? ProviderOrderId { get; init; }
    public string? ProviderTransactionId { get; init; }
    public string ProductReference { get; init; } = string.Empty;
    public string Purpose { get; init; } = string.Empty;
    public int? WalletCreditAmount { get; init; }
    public decimal Amount { get; init; }
    public string Currency { get; init; } = string.Empty;
    public PaymentOrderStatus Status { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public DateTime UpdatedAtUtc { get; init; }
    public DateTime? ExpiresAtUtc { get; init; }
    public DateTime? PaidAtUtc { get; init; }
    public DateTime? FulfilledAtUtc { get; init; }
    public string? FulfillmentReference { get; init; }
}

public sealed class AdminPaymentCheckoutSummary
{
    public long CheckoutSequenceId { get; init; }
    public string Provider { get; init; } = string.Empty;
    public string ProviderOrderId { get; init; } = string.Empty;
    public string? ProviderPaymentLinkId { get; init; }
    public string? CheckoutUrl { get; init; }
    public PaymentCheckoutStatus Status { get; init; }
    public DateTime ReservedAtUtc { get; init; }
    public DateTime? ReadyAtUtc { get; init; }
}

public sealed class AdminPaymentProviderEventSummary
{
    public Guid PaymentProviderEventId { get; init; }
    public string Provider { get; init; } = string.Empty;
    public string ProviderEventId { get; init; } = string.Empty;
    public string ProviderOrderId { get; init; } = string.Empty;
    public decimal Amount { get; init; }
    public string? Currency { get; init; }
    public PaymentProviderEventStatus NormalizedStatus { get; init; }
    public PaymentProviderEventOutcome ProcessingOutcome { get; init; }
    public string VerificationStatus { get; init; } = string.Empty;
    public DateTime ReceivedAtUtc { get; init; }
    public DateTime? ProcessedAtUtc { get; init; }
}

public sealed class AdminPaymentFulfillmentSummary
{
    public string FulfillmentReference { get; init; } = string.Empty;
    public PaymentFulfillmentKind Kind { get; init; }
    public Guid? WalletTransactionId { get; init; }
    public Guid? InventoryItemId { get; init; }
    public DateTime CompletedAtUtc { get; init; }
}

public sealed class AdminWalletTransactionResponse
{
    public Guid TransactionId { get; init; }
    public Guid? ActorAdminUserId { get; init; }
    public string? ActorAdminUsername { get; init; }
    public Guid UserId { get; init; }
    public string Username { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public WalletTransactionType Type { get; init; }
    public int Amount { get; init; }
    public int BalanceBefore { get; init; }
    public int BalanceAfter { get; init; }
    public Guid Reference { get; init; }
    public string Description { get; init; } = string.Empty;
    public DateTime CreatedAtUtc { get; init; }
}

public sealed class AdminPurchaseResponse
{
    public Guid PurchaseId { get; init; }
    public Guid UserId { get; init; }
    public string Username { get; init; } = string.Empty;
    public string? DisplayName { get; init; }
    public Guid ShopItemId { get; init; }
    public string ShopItemName { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public int PriceAtPurchase { get; init; }
    public Guid WalletTransactionId { get; init; }
    public PurchaseTransactionStatus Status { get; init; }
    public DateTime CreatedAtUtc { get; init; }
}
