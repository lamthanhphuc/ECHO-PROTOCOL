using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Rewards;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Text.Json;

namespace EchoProtocol.Api.Services;

public sealed class RewardService : IRewardService
{
    private const int MaximumPolicyVersionLength = 50;
    private const string TestOnlyRewardVersion = "TEST_ONLY_ZERO_V1";
    private const string TestOnlyProgressionVersion = "TEST_ONLY_NO_PROGRESS_V1";

    private readonly AppDbContext _db;
    private readonly IRewardPolicy _policy;
    private readonly IProgressionService _progressionService;
    private readonly TimeProvider _timeProvider;

    public RewardService(
        AppDbContext db,
        IRewardPolicy policy,
        IProgressionService progressionService,
        TimeProvider timeProvider)
    {
        _db = db;
        _policy = policy;
        _progressionService = progressionService;
        _timeProvider = timeProvider;
    }

    public async Task<ServiceResult<RewardProcessingResponse>> ProcessAsync(
        Guid matchId,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var result = await LoadResultForUpdateAsync(matchId, cancellationToken);
            if (result is null)
            {
                return Failure("Finalized match result not found", ErrorCodes.RewardResultNotFound);
            }

            await _db.Entry(result).Collection(item => item.Players).LoadAsync(cancellationToken);
            await _db.Entry(result).Reference(item => item.Match).LoadAsync(cancellationToken);
            await _db.Entry(result.Match).Collection(item => item.Players).LoadAsync(cancellationToken);

            if (result.RewardStatus == MatchRewardStatus.Completed)
            {
                await transaction.RollbackAsync(cancellationToken);
                _db.ChangeTracker.Clear();
                return await LoadCompletedResponseAsync(matchId, isReplay: true, cancellationToken);
            }

            if(MatchContentCatalog.IsSalvage(result.Match.MapId))await _db.SalvageCheckpoints.Where(x=>x.MatchId==matchId).LoadAsync(cancellationToken);
            bool salvage=MatchContentCatalog.IsSalvage(result.Match.MapId);
            if(salvage && (result.Match.RewardPolicyVersion is not (SalvageRewardPolicy.PolicyVersion or SalvageDailyRewardPolicy.PolicyVersion)
                || result.Match.ProgressionPolicyVersion != (result.Match.RewardPolicyVersion==SalvageDailyRewardPolicy.PolicyVersion?SalvageDailyProgressionPolicy.PolicyVersion:SalvageProgressionPolicy.PolicyVersion)
                || result.SalvageCompletedLevels is null || result.SalvageCompletedDays is null
                || !(result.Match.RewardPolicyVersion==SalvageDailyRewardPolicy.PolicyVersion?SalvageDailyRewardPolicy.ValidEvidence(result.SalvageCompletedLevels.Value,result.SalvageCompletedDays.Value):SalvageRewardPolicy.ValidEvidence(result.SalvageCompletedLevels.Value,result.SalvageCompletedDays.Value))
                || result.EvidenceVersion!=2 || result.Players.Any(p=>p.EvidenceComplete!=true)))
                return Failure("Missing approved Salvage reward evidence",ErrorCodes.RewardPolicyInvalid);

            if (result.RewardStatus != MatchRewardStatus.Pending ||
                result.Match.Status != MatchAuthorityStatus.Ended ||
                result.PlayerCount != result.Players.Count ||
                result.Players.Count == 0)
            {
                return Failure(
                    "Match result is not valid for reward processing",
                    ErrorCodes.RewardInvalidResult);
            }

            var checkpoint = salvage ? _db.SalvageCheckpoints.Local.SingleOrDefault(x => x.MatchId == matchId) : null;
            var eligibility = SalvageDailyCheckpoint.HasAssistedCheckpoint(checkpoint)
                ? MatchEligibility.DebugAssisted : MatchEligibility.Read(result);
            var nonRewarded = eligibility != MatchEligibility.Eligible;
            var policy = _policy;
            IProgressionService progressionService = _progressionService;
            if(salvage)
            {
                policy=result.Match.RewardPolicyVersion==SalvageDailyRewardPolicy.PolicyVersion?new SalvageDailyRewardPolicy():new SalvageRewardPolicy();
                progressionService=new ProgressionService(result.Match.RewardPolicyVersion==SalvageDailyRewardPolicy.PolicyVersion?new SalvageDailyProgressionPolicy():new SalvageProgressionPolicy());
            }
            if (!nonRewarded && !salvage)
            {
                var version = result.Match.RewardPolicyVersion;
                if (version is null)
                {
                    var legacySettings = await _db.RewardConfigurations.AsNoTracking()
                        .SingleOrDefaultAsync(configuration => configuration.Id == RewardConfiguration.SharedId, cancellationToken);
                    if (legacySettings?.PolicyKey is "REWARD_V2" or "REWARD_V3")
                        return Failure("Legacy match requires its original V1 snapshot", ErrorCodes.RewardPolicyInvalid);
                    if (legacySettings != null) policy = new RewardPolicyV1(legacySettings);
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(result.Match.RewardConfigurationJson))
                        return Failure("Missing match reward configuration", ErrorCodes.RewardPolicyInvalid);
                    RewardConfiguration settings;
                    try
                    {
                        settings = JsonSerializer.Deserialize<RewardConfiguration>(result.Match.RewardConfigurationJson)
                            ?? throw new JsonException();
                    }
                    catch (JsonException)
                    {
                        return Failure("Invalid match reward configuration", ErrorCodes.RewardPolicyInvalid);
                    }
                    if (settings.PolicyKey != version)
                        return Failure("Reward policy snapshot mismatch", ErrorCodes.RewardPolicyInvalid);
                    switch (version)
                    {
                        case "REWARD_V1":
                            policy = new RewardPolicyV1(settings);
                            progressionService = new ProgressionService(new ProgressionPolicyV1());
                            break;
                        case "REWARD_V3":
                            if (!settings.HasValidV3Settings() || result.EvidenceVersion != 2 ||
                                result.Players.Any(player => player.EvidenceComplete != true))
                                return Failure("Invalid V3 configuration or evidence", ErrorCodes.RewardPolicyInvalid);
                            policy = new RewardPolicyV3(settings);
                            progressionService = new ProgressionService(new ProgressionPolicyV3(settings));
                            break;
                        case "REWARD_V2":
                            if (!settings.HasValidV2Settings() ||
                                result.EvidenceVersion != 2 || result.Players.Any(player => player.EvidenceComplete != true))
                                return Failure("Invalid V2 reward configuration or evidence", ErrorCodes.RewardPolicyInvalid);
                            policy = new RewardPolicyV2(settings);
                            progressionService = new ProgressionService(new ProgressionPolicyV2(settings));
                            break;
                        default:
                            return Failure("Unsupported match reward policy", ErrorCodes.RewardPolicyInvalid);
                    }
                    if (result.Match.ProgressionPolicyVersion != progressionService.PolicyVersion)
                        return Failure("Progression policy snapshot mismatch", ErrorCodes.ProgressionPolicyInvalid);
                }
            }
            var rewardVersion = nonRewarded ? TestOnlyRewardVersion : policy.Version;
            var progressionVersion = nonRewarded
                ? TestOnlyProgressionVersion
                : progressionService.PolicyVersion;

            if (!nonRewarded)
            {
                if (!policy.IsConfigured)
                {
                    return Failure(
                        "No approved reward policy is configured",
                        ErrorCodes.RewardPolicyNotConfigured);
                }

                if (string.IsNullOrWhiteSpace(policy.Version) ||
                    policy.Version.Length > MaximumPolicyVersionLength)
                {
                    return Failure("Reward policy version is invalid", ErrorCodes.RewardPolicyInvalid);
                }

                if (!progressionService.IsConfigured)
                {
                    return Failure(
                        "No approved progression policy is configured",
                        ErrorCodes.ProgressionPolicyNotConfigured);
                }
            }

            IReadOnlyList<RewardAllocation> allocations;
            try
            {
                allocations = nonRewarded
                    ? result.Players.Select(player => new RewardAllocation(player.UserId, 0)).ToArray()
                    : policy.Calculate(CreateSnapshot(result));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                return Failure(
                    $"Reward policy rejected the stored result: {exception.Message}",
                    ErrorCodes.RewardPolicyInvalid);
            }

            var allocationFailure = ValidateAllocations(result.Players, allocations);
            if (allocationFailure is not null)
            {
                return Failure(allocationFailure, ErrorCodes.RewardPolicyInvalid);
            }

            var allocationsByUser = allocations.ToDictionary(item => item.UserId);
            var wallets = new Dictionary<Guid, Wallet>();
            foreach (var userId in result.Players.Select(item => item.UserId).Order())
            {
                var wallet = await LoadWalletForUpdateAsync(userId, cancellationToken);
                if (wallet is null)
                {
                    return Failure(
                        $"Wallet not found for result player {userId:D}",
                        ErrorCodes.RewardWalletNotFound);
                }

                wallets.Add(userId, wallet);
            }

            var profiles = new Dictionary<Guid, PlayerProfile>();
            foreach (var userId in result.Players.Select(item => item.UserId).Order())
            {
                var profile = await LoadProfileForUpdateAsync(userId, cancellationToken);
                if (profile is null)
                {
                    return Failure(
                        $"Player profile not found for result player {userId:D}",
                        ErrorCodes.ProgressionProfileNotFound);
                }

                profiles.Add(userId, profile);
            }

            Dictionary<Guid, ProgressionUpdate>? progressionByUser = null;
            if (!nonRewarded)
            {
                var progressionResult = progressionService.Calculate(CreateSnapshot(result), profiles);
                if (!progressionResult.IsSuccess)
                {
                    return Failure(progressionResult.Message, progressionResult.ErrorCode!);
                }

                progressionByUser = progressionResult.Data!.ToDictionary(item => item.UserId);
            }

            var balancesAfter = new Dictionary<Guid, int>();
            try
            {
                foreach (var (userId, wallet) in wallets)
                {
                    balancesAfter[userId] = checked(
                        wallet.Balance + allocationsByUser[userId].CurrencyAmount);
                    if (!nonRewarded)
                        _ = checked(profiles[userId].LifetimeExperiencePoints + progressionByUser![userId].ExperiencePointsAwarded);
                }
            }
            catch (OverflowException)
            {
                return Failure("Reward would overflow a wallet balance or lifetime XP", ErrorCodes.RewardPolicyInvalid);
            }

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            var responseGrants = new List<RewardGrantResponse>(result.Players.Count);
            foreach (var userId in wallets.Keys.Order())
            {
                var wallet = wallets[userId];
                var amount = allocationsByUser[userId].CurrencyAmount;
                var balanceBefore = wallet.Balance;
                var balanceAfter = balancesAfter[userId];
                var progression = nonRewarded ? null : progressionByUser![userId];
                var levelBefore = Math.Min(profiles[userId].Level, ProgressionCurveV3.LevelCap);
                var levelAfter = progression?.Level ?? levelBefore;
                var cosmetics = !nonRewarded ? await ProgressionCosmeticService.StageEligibleAsync(
                    _db, userId, levelAfter, now, cancellationToken) : [];
                var unlocked = levelAfter > levelBefore
                    ? (await LevelUnlockService.ReadAsync(_db, userId, levelAfter, progression!.ExperiencePoints,
                        profiles[userId].LevelCurveVersion, cancellationToken))
                        .Where(x => !x.Owned && x.RequiredLevel > levelBefore && x.RequiredLevel <= levelAfter).ToArray()
                    : [];

                _db.MatchRewardGrants.Add(new MatchRewardGrant
                {
                    Id = Guid.NewGuid(),
                    MatchId = matchId,
                    UserId = userId,
                    WalletId = wallet.Id,
                    CurrencyAmount = amount,
                    PolicyVersion = rewardVersion,
                    ExperiencePointsAwarded = progression?.ExperiencePointsAwarded ?? 0L,
                    LevelBefore = levelBefore,
                    LevelAfter = levelAfter,
                    UnlockedItemsJson = JsonSerializer.Serialize(unlocked),
                    CosmeticRewardsJson = JsonSerializer.Serialize(cosmetics),
                    ProgressionPolicyVersion = progressionVersion,
                    ProcessedAtUtc = now
                });
                _db.WalletTransactions.Add(new WalletTransaction
                {
                    Id = Guid.NewGuid(),
                    WalletId = wallet.Id,
                    Type = WalletTransactionType.MATCH_REWARD,
                    Amount = amount,
                    BalanceBefore = balanceBefore,
                    BalanceAfter = balanceAfter,
                    ReferenceId = matchId,
                    Description = $"Match reward ({rewardVersion})",
                    CreatedAtUtc = now
                });

                if (!nonRewarded)
                {
                    wallet.Balance = balanceAfter;
                    wallet.UpdatedAt = now;
                    var profile = profiles[userId];
                    profile.TotalMatches = progression!.TotalMatches;
                    profile.TotalWins = progression.TotalWins;
                    profile.ExperiencePoints = progression.ExperiencePoints;
                    profile.LifetimeExperiencePoints = checked(profile.LifetimeExperiencePoints + progression.ExperiencePointsAwarded);
                    profile.Level = progression.Level;
                    profile.UpdatedAt = now;
                }
                responseGrants.Add(new RewardGrantResponse
                {
                    UserId = userId,
                    CurrencyAmount = amount,
                    BalanceBefore = balanceBefore,
                    BalanceAfter = balanceAfter
                });
            }

            result.Eligibility = eligibility;
            result.RewardStatus = MatchRewardStatus.Completed;
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return ServiceResult<RewardProcessingResponse>.Success(new RewardProcessingResponse
            {
                MatchId = matchId,
                RewardStatus = MatchRewardStatus.Completed,
                PolicyVersion = rewardVersion,
                IsReplay = false,
                ProcessedAtUtc = now,
                Grants = responseGrants
            }, "Match rewards processed");
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.ChangeTracker.Clear();

            var replay = await LoadCompletedResponseAsync(matchId, isReplay: true, cancellationToken);
            return replay.IsSuccess
                ? replay
                : Failure(
                    "A conflicting reward ledger entry already exists",
                    ErrorCodes.RewardConflict);
        }
    }

    public async Task<ServiceResult<RewardMeResponse>> GetForUserAsync(
        Guid matchId,
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var result = await _db.MatchResults.AsNoTracking()
            .Where(item => item.MatchId == matchId)
            .Select(item => new { item.RewardStatus, item.Eligibility })
            .SingleOrDefaultAsync(cancellationToken);
        if (result is null)
        {
            return ServiceResult<RewardMeResponse>.Failure(
                "Finalized match result not found",
                ErrorCodes.RewardResultNotFound);
        }

        if (result.RewardStatus != MatchRewardStatus.Completed)
        {
            return ServiceResult<RewardMeResponse>.Failure(
                "Match reward is still pending",
                ErrorCodes.RewardPending);
        }

        var grant = await _db.MatchRewardGrants.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.MatchId == matchId && item.UserId == userId,
                cancellationToken);
        if (grant is null)
        {
            return ServiceResult<RewardMeResponse>.Failure(
                "Reward grant not found for current player",
                ErrorCodes.RewardGrantNotFound);
        }

        var ledger = await _db.WalletTransactions.AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.WalletId == grant.WalletId &&
                        item.Type == WalletTransactionType.MATCH_REWARD &&
                        item.ReferenceId == matchId,
                cancellationToken);
        if (ledger is null)
        {
            return ServiceResult<RewardMeResponse>.Failure(
                "Completed reward ledger entry is missing",
                ErrorCodes.RewardConflict);
        }

        var profile = await _db.PlayerProfiles.AsNoTracking()
            .SingleOrDefaultAsync(item => item.UserId == userId, cancellationToken);
        if (profile is null)
        {
            return ServiceResult<RewardMeResponse>.Failure(
                "Player profile not found",
                ErrorCodes.ProgressionProfileNotFound);
        }

        return ServiceResult<RewardMeResponse>.Success(new RewardMeResponse
        {
            MatchId = matchId,
            RewardStatus = MatchRewardStatus.Completed,
            Eligibility = result.Eligibility,
            CurrencyAmount = grant.CurrencyAmount,
            BalanceBefore = ledger.BalanceBefore,
            BalanceAfter = ledger.BalanceAfter,
            ExperiencePointsAwarded = grant.ExperiencePointsAwarded,
            CurrentExperiencePoints = profile.ExperiencePoints,
            CurrentLevel = Math.Min(profile.Level, ProgressionCurveV3.LevelCap),
            LevelBefore = grant.LevelBefore is int before ? Math.Min(before, ProgressionCurveV3.LevelCap) : null,
            LevelAfter = grant.LevelAfter is int after ? Math.Min(after, ProgressionCurveV3.LevelCap) : null,
            UnlockedItems = JsonSerializer.Deserialize<EchoProtocol.Api.DTOs.Player.LevelUnlockResponse[]>(grant.UnlockedItemsJson) ?? [],
            CosmeticRewards = JsonSerializer.Deserialize<EchoProtocol.Api.DTOs.Player.ProgressionCosmeticResponse[]>(grant.CosmeticRewardsJson) ?? [],
            PolicyVersion = grant.PolicyVersion,
            ProgressionPolicyVersion = grant.ProgressionPolicyVersion,
            ProcessedAtUtc = grant.ProcessedAtUtc
        }, "Match reward retrieved");
    }

    private async Task<MatchResult?> LoadResultForUpdateAsync(
        Guid matchId,
        CancellationToken cancellationToken)
    {
        if (_db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            return await _db.MatchResults
                .FromSqlInterpolated(
                    $"SELECT * FROM \"MatchResults\" WHERE \"MatchId\" = {matchId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await _db.MatchResults.SingleOrDefaultAsync(
            item => item.MatchId == matchId,
            cancellationToken);
    }

    private async Task<Wallet?> LoadWalletForUpdateAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (_db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            return await _db.Wallets
                .FromSqlInterpolated(
                    $"SELECT * FROM \"Wallets\" WHERE \"UserId\" = {userId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await _db.Wallets.SingleOrDefaultAsync(
            item => item.UserId == userId,
            cancellationToken);
    }

    private async Task<PlayerProfile?> LoadProfileForUpdateAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (_db.Database.ProviderName == "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            return await _db.PlayerProfiles
                .FromSqlInterpolated(
                    $"SELECT * FROM \"PlayerProfiles\" WHERE \"UserId\" = {userId} FOR UPDATE")
                .SingleOrDefaultAsync(cancellationToken);
        }

        return await _db.PlayerProfiles.SingleOrDefaultAsync(
            item => item.UserId == userId,
            cancellationToken);
    }

    private async Task<ServiceResult<RewardProcessingResponse>> LoadCompletedResponseAsync(
        Guid matchId,
        bool isReplay,
        CancellationToken cancellationToken)
    {
        var result = await _db.MatchResults.AsNoTracking()
            .SingleOrDefaultAsync(item => item.MatchId == matchId, cancellationToken);
        if (result is null)
        {
            return Failure("Finalized match result not found", ErrorCodes.RewardResultNotFound);
        }

        if (result.RewardStatus != MatchRewardStatus.Completed)
        {
            return Failure(
                "Reward processing did not complete",
                ErrorCodes.RewardConflict);
        }

        var grants = await _db.MatchRewardGrants.AsNoTracking()
            .Where(item => item.MatchId == matchId)
            .OrderBy(item => item.UserId)
            .ToListAsync(cancellationToken);
        var walletIds = grants.Select(item => item.WalletId).ToArray();
        var ledger = await _db.WalletTransactions.AsNoTracking()
            .Where(item => walletIds.Contains(item.WalletId) &&
                           item.Type == WalletTransactionType.MATCH_REWARD &&
                           item.ReferenceId == matchId)
            .ToDictionaryAsync(item => item.WalletId, cancellationToken);

        if (grants.Count != result.PlayerCount ||
            grants.Any(item => !ledger.ContainsKey(item.WalletId)))
        {
            return Failure(
                "Completed reward data is incomplete",
                ErrorCodes.RewardConflict);
        }

        return ServiceResult<RewardProcessingResponse>.Success(new RewardProcessingResponse
        {
            MatchId = matchId,
            RewardStatus = MatchRewardStatus.Completed,
            PolicyVersion = grants.Select(item => item.PolicyVersion).Distinct().Single(),
            IsReplay = isReplay,
            ProcessedAtUtc = grants.Max(item => item.ProcessedAtUtc),
            Grants = grants.Select(grant =>
            {
                var entry = ledger[grant.WalletId];
                return new RewardGrantResponse
                {
                    UserId = grant.UserId,
                    CurrencyAmount = grant.CurrencyAmount,
                    BalanceBefore = entry.BalanceBefore,
                    BalanceAfter = entry.BalanceAfter
                };
            }).ToArray()
        }, "Match rewards already processed");
    }

    private RewardMatchSnapshot CreateSnapshot(MatchResult result) => new(
        result.MatchId,
        result.Outcome,
        result.ObjectiveCompletion,
        result.DurationSeconds,
        result.Players.OrderBy(item => item.UserId).Select(item => new RewardPlayerSnapshot(
            item.UserId,
            item.Survived,
            item.Disconnected,
            item.DetectionCount,
            item.DownedCount,
            item.ReviveCount,
            item.ObjectiveContribution,
            item.ObjectiveActions,
            item.RescueActions,
            item.EvidenceComplete,
            ParticipationSeconds(result, item.UserId))).ToArray(), result.Match.MapId, result.Match.Difficulty, result.SalvageCompletedLevels, result.SalvageCompletedDays, result.SalvageUsedDebugCheats==true, ReadSalvageRewardStart(result.MatchId));

    private int ReadSalvageRewardStart(Guid id)
    {
        var json=_db.SalvageCheckpoints.Local.FirstOrDefault(x=>x.MatchId==id)?.StateJson;
        if(string.IsNullOrEmpty(json))return 0;
        using var document=System.Text.Json.JsonDocument.Parse(json);
        var root = document.RootElement;
        int startDays = root.TryGetProperty("rewardStartDays", out var start) ? start.GetInt32() : 0;
        return Math.Max(0, startDays - Math.Max(0, SalvageDailyCheckpoint.DemoStartDay(root) - 1));
    }
    private static int ParticipationSeconds(MatchResult result, Guid userId)
    {
        var binding = result.Match.Players.SingleOrDefault(player => player.UserId == userId);
        if (binding is null) return 0;
        var start = binding.BoundAtUtc > result.StartedAtUtc ? binding.BoundAtUtc : result.StartedAtUtc;
        var end = binding.DisconnectedAtUtc is { } disconnected && disconnected < result.EndedAtUtc
            ? disconnected : result.EndedAtUtc;
        var connectedMilliseconds = (end - start).TotalMilliseconds - binding.GameplayDisconnectedMilliseconds;
        return (int)Math.Clamp(Math.Floor(connectedMilliseconds / 1000d), 0, result.DurationSeconds);
    }

    private static string? ValidateAllocations(
        ICollection<MatchResultPlayer> players,
        IReadOnlyList<RewardAllocation>? allocations)
    {
        if (allocations is null || allocations.Count != players.Count)
        {
            return "Reward policy must return exactly one allocation per result player";
        }

        if (allocations.Any(item => item.UserId == Guid.Empty || item.CurrencyAmount < 0) ||
            allocations.Select(item => item.UserId).Distinct().Count() != allocations.Count)
        {
            return "Reward policy returned an invalid or duplicate allocation";
        }

        var playerIds = players.Select(item => item.UserId).ToHashSet();
        return allocations.Any(item => !playerIds.Contains(item.UserId))
            ? "Reward policy returned an allocation for a user outside the stored result"
            : null;
    }

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation
        };

    private static ServiceResult<RewardProcessingResponse> Failure(string message, string code) =>
        ServiceResult<RewardProcessingResponse>.Failure(message, code);
}
