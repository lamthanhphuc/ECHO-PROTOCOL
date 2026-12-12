using System.Linq.Expressions;
using EchoProtocol.Api.Entities;

namespace EchoProtocol.Api.Services;

internal static class MatchEligibility
{
    internal const string Production = "PRODUCTION";
    internal const string Practice = "PRACTICE";
    internal const string Qa = "QA";
    internal const string Eligible = "ELIGIBLE_V1";
    internal const string DebugAssisted = "DEBUG_ASSISTED_V1";
    internal const string PracticeMatch = "PRACTICE_V1";
    internal const string QaMatch = "QA_V1";
    internal const string Unknown = "UNKNOWN_V1";

    internal static string ForResult(MatchAuthorityBinding match, bool? usedDebugCheats)
    {
        if (usedDebugCheats == true) return DebugAssisted;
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

    internal static string Read(MatchResult result)
    {
        if (result.SalvageUsedDebugCheats == true) return DebugAssisted;
        if (result.Eligibility is { } recorded && recorded != Eligible) return recorded;
        return ForResult(result.Match, false);
    }

    internal static readonly Expression<Func<MatchAuthorityBinding, bool>> ForProductionBindings = match =>
        (match.MatchPurpose == null || match.MatchPurpose == Production) &&
        (match.MatchDataPolicy == RemoteFixedBalanceContract.Standard ||
         (match.MapId == MatchContentCatalog.SalvageMap &&
          (match.RewardPolicyVersion == SalvageRewardPolicy.PolicyVersion ||
           match.RewardPolicyVersion == SalvageDailyRewardPolicy.PolicyVersion)));

    internal static readonly Expression<Func<MatchResult, bool>> ForProductionResults = result =>
        result.SalvageUsedDebugCheats != true &&
        (result.Eligibility == Eligible || result.Eligibility == null) &&
        (result.Match.MatchPurpose == null || result.Match.MatchPurpose == Production) &&
        (result.Match.MatchDataPolicy == RemoteFixedBalanceContract.Standard ||
         (result.Match.MapId == MatchContentCatalog.SalvageMap &&
          (result.Match.RewardPolicyVersion == SalvageRewardPolicy.PolicyVersion ||
           result.Match.RewardPolicyVersion == SalvageDailyRewardPolicy.PolicyVersion)));

    internal static IQueryable<MatchResult> ForProfileResults(IQueryable<MatchResult> source) =>
        source.Where(ForProductionResults).Where(result => result.Match.MapId != MatchContentCatalog.SalvageMap);

    internal static bool ContributesToProfiles(MatchResult result) =>
        result.Match.MapId != MatchContentCatalog.SalvageMap && Read(result) == Eligible;
}
