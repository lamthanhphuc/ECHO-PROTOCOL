using EchoProtocol.Api.Data;
using EchoProtocol.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

internal static class AdminMatchScope
{
    internal static IQueryable<MatchAuthorityBinding> StartedThrough(
        this IQueryable<MatchAuthorityBinding> source, DateTime through) =>
        source.Where(match => match.StartedAtUtc != null && match.StartedAtUtc <= through);

    // An unfinished production match can count as a start before it has a result.
    internal static IQueryable<MatchAuthorityBinding> WithEligibleOrPendingResult(
        this IQueryable<MatchAuthorityBinding> source) =>
        source.Where(match => match.Result == null || match.Result.SalvageUsedDebugCheats != true
            && (match.Result.Eligibility == null || match.Result.Eligibility == MatchEligibility.Eligible));

    internal static IQueryable<MatchAuthorityBinding> OfficialStarts(
        this IQueryable<MatchAuthorityBinding> source, DateTime through) =>
        source.Where(MatchEligibility.ForProductionBindings).WithEligibleOrPendingResult().StartedThrough(through);

    internal static IQueryable<MatchAuthorityBinding> MapStarts(
        this IQueryable<MatchAuthorityBinding> source, DateTime through)
    {
        var maps = MatchContentCatalog.Entries.Select(entry => entry.Map).Append(MatchContentCatalog.SalvageMap).ToArray();
        return source.OfficialStarts(through).Where(match => maps.Contains(match.MapId));
    }

    internal static IQueryable<MatchResult> OfficialResults(AppDbContext db, DateTime through) =>
        db.MatchResults.AsNoTracking().Where(MatchEligibility.ForProductionResults)
            .Where(result => result.EndedAtUtc <= through);
}
