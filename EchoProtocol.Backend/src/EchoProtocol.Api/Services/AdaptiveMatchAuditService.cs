using System.Text.Json;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Data.Telemetry;
using EchoProtocol.Api.DTOs.Scenarios;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using MongoDB.Driver;

namespace EchoProtocol.Api.Services;

internal sealed record AdaptiveSourceStatus(Guid MatchId, string ReasonCode, DateTime CheckedAtUtc)
{
    public static object CacheKey(Guid matchId) => (typeof(AdaptiveSourceStatus), matchId);
}

internal sealed record AdaptivePressureComponentEvidence(string Channel, double? Value);
internal sealed record AdaptivePlayerPressureEvidence(Guid UserId, double? VerifiedScore, double? ConservativeLowerBound,
    AdaptivePressureComponentEvidence[] Components, int? Tier, string TierStatus);
internal sealed record AdaptiveRuntimePlanEvidence(int? Revision, string? Fingerprint, bool HostApplied, bool BehaviorallyVerified,
    IReadOnlyDictionary<string, double?> Values);
internal sealed record AdaptiveSupportEvidence(int OrdinaryActions, int EmergencyActions);
internal sealed record AdaptiveMatchEvidenceDiagnostics(string? SourceFingerprint, int? PhaseOrdinal, int? SourcePlanRevision,
    string? SourcePlanFingerprint, bool? PressureComplete,
    string PressureStatus, string[] MissingChannels, string CompleteTierStatus, AdaptivePlayerPressureEvidence[] Players,
    AdaptiveRuntimePlanEvidence? RuntimePlan, AdaptiveSupportEvidence Support);

public sealed class AdaptiveMatchAuditService(AppDbContext db, ITelemetryEventRepository telemetry,
    ILogger<AdaptiveMatchAuditService> logger, IMemoryCache cache, ProfileTuningService tuning)
{
    public async Task<ServiceResult<object>> GetAsync(Guid matchId, CancellationToken ct)
    {
        var match = await db.MatchAuthorityBindings.AsNoTracking().Where(x => x.MatchId == matchId)
            .Select(x => new { x.Status, x.BalanceSource, x.BalanceVersion, x.BalanceHash, x.BalanceBuildVersion, x.MatchDataPolicy, x.MatchPurpose }).SingleOrDefaultAsync(ct);
        if (match is null)
            return ServiceResult<object>.Failure("Match was not found", ErrorCodes.NotFound);
        var preMatch = await db.ScenarioDecisions.AsNoTracking().Where(x => x.MatchId == matchId)
            .OrderByDescending(x => x.IsCurrent).ThenByDescending(x => x.CommittedAtUtc)
            .Select(x => new
            {
                x.DecisionId, x.ScenarioConfigId, x.ScenarioConfigVersion, x.PolicyConfigVersion, x.PolicyVersion, x.ProfileTuningVersion,
                x.ResolutionMode, x.ResolutionResult, x.UsedFixedFallback, x.FallbackReasonCode, x.PreMatchRule,
                x.FallbackConfigId, x.FallbackConfigVersion, x.CommittedAtUtc, x.IsCurrent,
                x.Snapshot.Validity, x.Snapshot.TeamSize, x.ScenarioConfig.SupportItemBudget, x.ScenarioConfig.ChaseSpeed,
                AppliedAtUtc = x.ApplyReceipt == null ? (DateTime?)null : x.ApplyReceipt.AppliedAtUtc
            }).ToArrayAsync(ct);
        var ledger = await db.AEDV02Decisions.AsNoTracking().Where(x => x.MatchId == matchId)
            .OrderBy(x => x.PlanRevision).ToArrayAsync(ct);
        var clients = await (from item in db.Set<AEDV02ClientObservation>().AsNoTracking()
                             join decision in db.AEDV02Decisions on item.DecisionId equals decision.DecisionId
                             where decision.MatchId == matchId
                             orderby item.ObservedAtUtc
                             select item).ToListAsync(ct);
        var clientsByDecision = clients.ToLookup(x => x.DecisionId);
        var latestSourceJson = await db.Set<AEDV02VerifiedSource>().AsNoTracking().Where(x => x.MatchId == matchId)
            .OrderByDescending(x => x.VerifiedAtUtc).Select(x => x.ReconstructedJson).FirstOrDefaultAsync(ct);
        AEDV02SourceResult? latestSource = null;
        try { if (latestSourceJson != null) latestSource = JsonSerializer.Deserialize<AEDV02SourceResult>(latestSourceJson); }
        catch (JsonException) { }
        IReadOnlyList<TelemetryEventDocument>? accepted = null;
        var pending = ledger.Any(x => x.ApplyStatus == "PENDING");
        var profile = await db.MatchProfileProcessingJobs.AsNoTracking().Where(x => x.MatchId == matchId)
            .Select(x => new { x.Status, x.Attempts, x.LastError, x.NextAttemptAtUtc, x.ProfileTuningVersion }).SingleOrDefaultAsync(ct);
        var mayReprocess = match.Status == MatchAuthorityStatus.Ended && (profile?.Status is "COMPLETED" or "FAILED" or "INVALID") &&
            await MatchEligibility.ForProfileResults(db.MatchResults).AnyAsync(x => x.MatchId == matchId, ct);
        if (pending || mayReprocess)
        {
            using var evidenceTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            evidenceTimeout.CancelAfter(TimeSpan.FromSeconds(3));
            try { accepted = await telemetry.LoadAcceptedMatchEventsAsync(matchId, evidenceTimeout.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Adaptive host evidence read timed out for {MatchId}", matchId);
            }
            catch (Exception ex) when (ex is MongoException or TimeoutException)
            {
                logger.LogWarning(ex, "Adaptive host evidence unavailable for {MatchId}", matchId);
            }
        }
        var plans = ledger.ToDictionary(x => x.PlanRevision, x => JsonSerializer.Deserialize<double[]>(x.PlanValuesJson)!);
        var normal = AEDV02Plan.Normal().ToArray();
        var resolvedByRevision = ledger.ToDictionary(x => x.PlanRevision, AEDV02DecisionService.ReadResolvedValues);
        var snapshot = resolvedByRevision.Values.Any(x => x?.Length == 13) &&
            match.BalanceSource == "REMOTE_FIXED" && match.BalanceVersion != null
            ? await db.RemoteFixedBalanceVersions.AsNoTracking().Where(x => x.Version == match.BalanceVersion)
                .Select(x => x.SnapshotJson).SingleOrDefaultAsync(ct) : null;
        var locked = RemoteFixedBalanceContract.AdaptiveBasis(
            snapshot != null && RemoteFixedBalanceContract.ComputeHash(snapshot) == match.BalanceHash ? snapshot : null,
            match.BalanceBuildVersion).Values;
        var keys = Enum.GetNames<AEDV02Key>();
        var decisions = ledger.Select(x =>
        {
            var before = plans.GetValueOrDefault(x.ExpectedPlanRevision, normal).ToArray();
            var after = plans[x.PlanRevision].ToArray();
            var resolved = resolvedByRevision[x.PlanRevision];
            if (resolved is { Length: 13 })
            {
                before = locked[..12];
                resolvedByRevision.GetValueOrDefault(x.ExpectedPlanRevision)?.Take(12).ToArray().CopyTo(before, 0);
                after = resolved[..12];
            }
            else if (resolved != null)
            {
                int chase = (int)AEDV02Key.ChaseSpeed;
                before[chase] = x.PreviousChaseSpeed ?? resolved[chase];
                after[chase] = resolved[chase];
                for (int i = 0; i < after.Length; i++)
                    if (i != chase) after[i] = before[i];
            }
            var hostApplied = x.ApplyStatus is "APPLIED" or "FAILED_EFFECT" || x.ApplyStatus == "PENDING" &&
                accepted is not null && AEDV02DecisionService.HasAcceptedCommit(accepted, x, null);
            var isApplied = IsVerifiedReceipt(x);
            return new
            {
                x.DecisionId, x.PhaseOrdinal, x.DecisionPoint, x.TargetPhaseName, x.ChangedKey, x.PolicyVersion, x.CatalogVersion,
                x.ApprovalStatus, x.ApplyStatus, x.ReasonCode, x.CreatedAtUtc, x.ExpectedPlanRevision, x.PlanRevision,
                EligibilityStatus = x.ApprovalStatus == "APPROVED" ? "ELIGIBLE" : "REJECTED",
                IsEligible = x.ApprovalStatus == "APPROVED", IsRejected = x.ApprovalStatus == "HOLD",
                IsApproved = x.ApprovalStatus == "APPROVED", IsApplied = isApplied,
                BehaviorallyVerified = isApplied && RequiresVerifiedMaterialization(x),
                HostAppliedRevision = hostApplied ? x.PlanRevision : (int?)null,
                Changes = keys.Select((key, index) => new { Key = key, Before = before[index], After = after[index] })
                    .Where(change => change.Before != change.After).ToArray(),
                ClientObservations = clientsByDecision[x.DecisionId].Select(client => new { client.UserId, client.ObservedAtUtc }).ToArray(),
                ApplyReceipt = x.ReceiptId == null ? null : new { x.ReceiptId, x.EffectEventId, x.AppliedTick, x.AppliedAtUtc }
            };
        }).ToArray();
        var latestAppliedRevision = decisions.LastOrDefault(x => x.HostAppliedRevision.HasValue)?.HostAppliedRevision;
        var latestPlanRow = latestAppliedRevision.HasValue
            ? ledger.Single(x => x.PlanRevision == latestAppliedRevision.Value) : null;
        var latestPlanValues = latestPlanRow == null ? null : ReadPlanValues(latestPlanRow);
        var ordinarySupport = 0; var emergencySupport = 0;
        foreach (var row in ledger.Where(x => x.ApprovalStatus == "APPROVED" && x.ApplyStatus != "ABORTED" && x.ChangedKey == "SupportTool"))
        {
            try
            {
                var kind = JsonSerializer.Deserialize<AEDV02DecisionRequest>(row.ProposalJson)?.Support?.Kind;
                if (kind == "ORDINARY") ordinarySupport++;
                else if (kind == "EMERGENCY") emergencySupport++;
            }
            catch (JsonException) { }
        }
        var evidence = BuildEvidenceDiagnostics(latestSource, latestPlanRow, latestPlanValues,
            new AdaptiveSupportEvidence(ordinarySupport, emergencySupport), latestPlanRow != null);
        var review = mayReprocess && accepted is not null
            ? await tuning.ReviewReprocessAsync(matchId, accepted, ct) : default;
        var reprocessBlock = mayReprocess && accepted is null ? "UNAVAILABLE" : review.Block;
        mayReprocess &= reprocessBlock is null;
        var stored = await db.TeamProfiles.AsNoTracking().SingleOrDefaultAsync(x => x.MatchId == matchId, ct);
        var preview = profile?.Status == "COMPLETED" && stored is
            { ProcessingStatus: TeamProfileProcessingStatus.Processed, ProcessingReason: "PHASE_REGISTRY_NOT_CONFIGURED", ObjectiveTimeSeconds: null }
            && review.Projection?.SourceFingerprint == stored.SourceFingerprint && !string.IsNullOrWhiteSpace(tuning.PhaseRegistryVersion)
            ? review.Projection : null;
        var teamProfile = stored is null ? null : new
        {
            stored.PhaseRegistryVersion,
            ObjectivePreview = preview is null ? null : new
            {
                Version = tuning.PhaseRegistryVersion, Seconds = preview.ObjectiveTimeSeconds,
                Status = preview.ObjectiveTimeStatus.ToString(), Reason = preview.ProcessingReason
            },
            stored.ProcessingRevision, Status = stored.ProcessingStatus.ToString(), stored.ProcessingReason, stored.TelemetryCompleteness,
            stored.ProfileFormulaVersion, stored.TeamPerformanceFormulaVersion, stored.UpdatedAtUtc,
            stored.ObjectiveTimeSeconds, ObjectiveTimeStatus = stored.ObjectiveTimeStatus.ToString(),
            stored.SurvivalScore, SurvivalStatus = stored.SurvivalStatus.ToString(),
            stored.TeamworkScore, TeamworkStatus = stored.TeamworkStatus.ToString(),
            stored.ResourceEfficiencyScore, ResourceStatus = stored.ResourceEfficiencyScoreStatus.ToString(),
            stored.TeamPerformanceScore, PerformanceStatus = stored.TeamPerformanceStatus.ToString()
        };
        cache.TryGetValue<AdaptiveSourceStatus>(AdaptiveSourceStatus.CacheKey(matchId), out var sourceStatus);
        return ServiceResult<object>.Success(new
        {
            Baseline = match.BalanceSource is null ? null : new
            {
                Source = match.BalanceSource, Version = match.BalanceVersion,
                Hash = match.BalanceHash, match.MatchDataPolicy, match.MatchPurpose, BuildVersion = match.BalanceBuildVersion
            },
            preMatch, decisions, profile, teamProfile, mayReprocess, reprocessBlock, evidence, SourceStatus = sourceStatus, HostEvidenceUnavailable = pending && accepted is null
        });
    }

    internal static AdaptiveMatchEvidenceDiagnostics BuildEvidenceDiagnostics(AEDV02SourceResult? source,
        AEDV02Decision? planRow, double[]? planValues, AdaptiveSupportEvidence support, bool hostApplied)
    {
        var complete = source?.PressureComplete == true;
        var missing = source?.MissingChannels ?? [];
        bool resourceOnlyMissing = !complete && missing.Length == 1 && missing[0] == "ResourceAccess";
        var players = source?.PlayerPressure.OrderBy(x => x.Key).Select(item =>
        {
            var raw = source.PressureComponents.GetValueOrDefault(item.Key) ?? [];
            var components = Enum.GetNames<AEDV02PressureChannel>().Select((channel, index) =>
                new AdaptivePressureComponentEvidence(channel,
                    index < raw.Length && !(channel == nameof(AEDV02PressureChannel.Resource) && missing.Contains("ResourceAccess", StringComparer.Ordinal))
                        ? raw[index] : null)).ToArray();
            return new AdaptivePlayerPressureEvidence(item.Key, complete ? item.Value : null,
                resourceOnlyMissing ? item.Value : null, components,
                complete ? AEDV02PilotPolicy.Tier(item.Value) : null,
                complete ? "VERIFIED" : "UNAVAILABLE_COMPLETE_PRESSURE_REQUIRED");
        }).ToArray() ?? [];
        var keys = Enum.GetNames<AEDV02Key>().Take(12).ToArray();
        IReadOnlyDictionary<string, double?> values = keys.Select((key, index) => (key,
                Value: planValues is { Length: >= 12 } ? (double?)planValues[index] : null))
            .ToDictionary(x => x.key, x => x.Value, StringComparer.Ordinal);
        var verified = planRow != null && IsVerifiedReceipt(planRow) && RequiresVerifiedMaterialization(planRow);
        var runtimePlan = new AdaptiveRuntimePlanEvidence(planRow?.PlanRevision ?? source?.PlanRevision,
            planRow?.PlanFingerprint, hostApplied, verified, values);
        return new(source?.Fingerprint, source?.PhaseOrdinal, source?.PlanRevision, source?.PlanFingerprint, source == null ? null : complete,
            source == null ? "UNAVAILABLE" : complete ? "VERIFIED_COMPLETE" : "VERIFIED_PARTIAL",
            missing, complete ? "AVAILABLE" : "UNAVAILABLE_COMPLETE_PRESSURE_REQUIRED", players, runtimePlan, support);
    }

    private static double[]? ReadPlanValues(AEDV02Decision row)
    {
        var resolved = AEDV02DecisionService.ReadResolvedValues(row);
        if (resolved is { Length: 13 }) return resolved[..12];
        try
        {
            var values = JsonSerializer.Deserialize<double[]>(row.PlanValuesJson);
            return values is { Length: >= 12 } ? values[..12] : null;
        }
        catch (JsonException) { return null; }
    }

    // SupportTool confirmation requires an accepted lifecycle and the spawned instance in the world.
    // Other receipts establish plan, consumer parameter, or reservation readback.
    private static bool RequiresVerifiedMaterialization(AEDV02Decision row) => row.ChangedKey == "SupportTool";

    internal static bool IsVerifiedReceipt(AEDV02Decision row) => row.ApprovalStatus == "APPROVED" && row.ApplyStatus == "APPLIED" &&
        row.ReceiptId is { } receipt && receipt != Guid.Empty && row.EffectEventId is { } effect && effect != Guid.Empty &&
        row.AppliedTick is >= 0 && row.AppliedAtUtc.HasValue;
}
