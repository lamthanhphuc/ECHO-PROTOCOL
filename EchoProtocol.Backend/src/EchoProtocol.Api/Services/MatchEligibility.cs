using System.Linq.Expressions;
using EchoProtocol.Api.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;

namespace EchoProtocol.Api.Services;

internal static class MatchEligibility
{
    internal const string Production = "PRODUCTION";
    internal const string Practice = "PRACTICE";
    internal const string Qa = "QA";
    internal const string Eligible = "ELIGIBLE_V1";
    internal const string RewardedDemo = "DEMO_REWARDED_V1";
    internal const string DebugAssisted = "DEBUG_ASSISTED_V1";
    internal const string PracticeMatch = "PRACTICE_V1";
    internal const string QaMatch = "QA_V1";
    internal const string Unknown = "UNKNOWN_V1";
    private const string AllowDemoRewardsProperty = "allowDemoRewards";

    internal static void AllowDemoRewards(MatchAuthorityBinding match)
    {
        // Keep the decision in the immutable reward snapshot alongside the reward policy.
        var snapshot = JsonNode.Parse(match.RewardConfigurationJson!)!.AsObject();
        snapshot[AllowDemoRewardsProperty] = true;
        match.RewardConfigurationJson = snapshot.ToJsonString();
    }

    private static bool DemoRewardsAllowed(MatchAuthorityBinding match)
    {
        if (match.MatchPurpose != Production || string.IsNullOrEmpty(match.RewardConfigurationJson))
            return false;

        try
        {
            using var snapshot = JsonDocument.Parse(match.RewardConfigurationJson);
            return snapshot.RootElement.ValueKind == JsonValueKind.Object &&
                snapshot.RootElement.TryGetProperty(AllowDemoRewardsProperty, out var allowed) &&
                allowed.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static string ForResult(MatchAuthorityBinding match, bool? usedDebugCheats)
    {
        if (usedDebugCheats == true) return DemoRewardsAllowed(match) ? RewardedDemo : DebugAssisted;
        if (match.MatchPurpose == Practice) return PracticeMatch;
        if (match.MatchPurpose == Qa) return QaMatch;
        if (match.MatchPurpose is not (null or Production)) return Unknown;

        // Historical Salvage used TEST_ONLY for telemetry alongside approved rewards.
        if (match.MatchDataPolicy == RemoteFixedBalanceContract.Standard ||
            (match.MapId == MatchContentCatalog.SalvageMap &&
             match.RewardPolicyVersion is SalvageRewardPolicy.PolicyVersion or SalvageDailyRewardPolicy.PolicyVersion))
            return usedDebugCheats == false ? Eligible : Unknown;

        return match.MatchDataPolicy == RemoteFixedBalanceContract.TestOnly ? QaMatch : Unknown;
    }

    internal static bool ReceivesRewards(string eligibility) => eligibility is Eligible or RewardedDemo;

    internal static string Read(MatchResult result, bool assistedCheckpoint = false)
    {
        if (result.Eligibility == RewardedDemo)
            return DemoRewardsAllowed(result.Match) ? RewardedDemo : DebugAssisted;
        if (assistedCheckpoint || result.SalvageUsedDebugCheats == true) return DebugAssisted;
        if (result.Eligibility is { } recorded && recorded != Eligible) return recorded;
        return ForResult(result.Match, false);
    }

    internal static readonly Expression<Func<MatchAuthorityBinding, bool>> ForProductionBindings = match =>
        (match.MatchPurpose == null || match.MatchPurpose == Production) &&
        (match.MatchDataPolicy == RemoteFixedBalanceContract.Standard ||
         (match.MapId == MatchContentCatalog.SalvageMap &&
          (match.RewardPolicyVersion == SalvageRewardPolicy.PolicyVersion ||
           match.RewardPolicyVersion == SalvageDailyRewardPolicy.PolicyVersion)));

    internal static readonly Expression<Func<MatchResult, bool>> ForProductionResults = ForResults(false);
    internal static readonly Expression<Func<MatchResult, bool>> ForRankedResults = ForResults(true);

    private static Expression<Func<MatchResult, bool>> ForResults(bool includeDemo) => result =>
        (includeDemo && result.Match.MatchPurpose == Production && result.Eligibility == RewardedDemo &&
            result.RewardStatus == MatchRewardStatus.Completed)
        || (result.SalvageUsedDebugCheats != true &&
            (result.Eligibility == Eligible || result.Eligibility == null) &&
            (result.Match.MatchPurpose == null || result.Match.MatchPurpose == Production) &&
            (result.Match.MatchDataPolicy == RemoteFixedBalanceContract.Standard ||
             (result.Match.MapId == MatchContentCatalog.SalvageMap &&
              (result.Match.RewardPolicyVersion == SalvageRewardPolicy.PolicyVersion ||
               result.Match.RewardPolicyVersion == SalvageDailyRewardPolicy.PolicyVersion))));

    internal static IQueryable<MatchResult> ForProfileResults(IQueryable<MatchResult> source) =>
        source.Where(ForProductionResults).Where(result => result.Match.MapId != MatchContentCatalog.SalvageMap);

    internal static IQueryable<MatchProfileProcessingJob> ProductionJobs(AppDbContext db) =>
        db.MatchProfileProcessingJobs.Where(job =>
            (!db.MatchAuthorityBindings.Any(m => m.MatchId == job.MatchId) ||
             db.MatchAuthorityBindings.Where(ForProductionBindings)
                .Any(m => m.MatchId == job.MatchId && m.MapId != MatchContentCatalog.SalvageMap)) &&
            (!db.MatchResults.Any(r => r.MatchId == job.MatchId) ||
             ForProfileResults(db.MatchResults).Any(r => r.MatchId == job.MatchId)));

    internal static bool ContributesToProfiles(MatchResult result) =>
        result.Match.MapId != MatchContentCatalog.SalvageMap && Read(result) == Eligible;
}
