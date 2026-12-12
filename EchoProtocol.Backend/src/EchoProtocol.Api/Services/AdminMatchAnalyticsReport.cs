using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public static class AdminMatchAnalyticsReport
{
    public static async Task<AdminMatchAnalyticsResponse> ReadAsync(AppDbContext db, DateTime nowUtc, int days,
        string? map, string? difficulty, CancellationToken ct)
    {
        var today = DateOnly.FromDateTime(nowUtc.AddHours(7));
        var first = today.AddDays(1 - days);
        var since = first.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
        var productionMatches = db.MatchAuthorityBindings.AsNoTracking().Where(MatchEligibility.ForProductionBindings);
        var difficultyMatches = difficulty == null ? productionMatches
            : productionMatches.Where(match => match.Difficulty == difficulty);
        var matches = difficultyMatches;
        if (map != null) matches = matches.Where(match => match.MapId == map);


        var results = db.MatchResults.AsNoTracking().Where(MatchEligibility.ForProductionResults)
            .Where(result => result.EndedAtUtc >= since && result.EndedAtUtc <= nowUtc
                && matches.Any(match => match.MatchId == result.MatchId));
        var resultRows = await results.GroupBy(result => new { result.Match.MapId, result.Match.Difficulty })
            .Select(group => new AdminMatchAnalyticsRow(group.Key.MapId, group.Key.Difficulty, group.Count(),
                group.Count(result => result.Outcome == MatchOutcome.WIN), group.Average(result => result.DurationSeconds),
                group.Sum(result => result.Players.Count), group.Sum(result => result.Players.Count(player => player.Survived)),
                group.Where(result => result.EvidenceVersion != null)
                    .Average(result => (decimal?)result.ObjectiveCompletion),
                group.Where(result => result.Outcome == MatchOutcome.WIN && result.DurationSeconds > 0)
                    .Average(result => (double?)result.DurationSeconds),
                group.Where(result => result.Outcome == MatchOutcome.LOSE && result.DurationSeconds > 0)
                    .Average(result => (double?)result.DurationSeconds)))
            .ToArrayAsync(ct);

        var resultPlayers = db.MatchResultPlayers.AsNoTracking()
            .Where(player => results.Any(result => result.MatchId == player.MatchId));
        var countsByPlayer = resultPlayers.GroupBy(player => player.UserId).Select(group => group.Count());
        var participation = await countsByPlayer.GroupBy(_ => 1).Select(group => new
        {
            Players = group.Count(), Participations = group.Sum(), SingleMatchPlayers = group.Count(count => count == 1)
        }).SingleOrDefaultAsync(ct);
        var countsByMatch = resultPlayers.GroupBy(player => player.MatchId).Select(group => group.Count());
        var teamSizes = await countsByMatch.GroupBy(count => count)
            .OrderBy(group => group.Key)
            .Select(group => new AdminMatchTeamSizeCount(group.Key, group.Count())).ToArrayAsync(ct);

        var gameplay = await db.MatchResultPlayers.AsNoTracking()
            .Where(player => player.EvidenceComplete == true && results.Any(result => result.MatchId == player.MatchId))
            .GroupBy(player => new { player.MatchResult.Match.MapId, player.MatchResult.Match.Difficulty })
            .Select(group => new AdminMatchGameplayRow(group.Key.MapId, group.Key.Difficulty, group.Count(),
                group.Sum(player => (long)player.DownedCount), group.Sum(player => (long)player.ReviveCount),
                group.Sum(player => (long)player.DetectionCount), group.Sum(player => (long)player.ObjectiveContribution),
                group.Count(player => player.ObjectiveActions.HasValue) == 0 ? null
                    : group.Sum(player => (long?)player.ObjectiveActions),
                group.Count(player => player.RescueActions.HasValue) == 0 ? null
                    : group.Sum(player => (long?)player.RescueActions)))
            .ToArrayAsync(ct);

        var connectionEvents = db.MatchConnectionEvents.AsNoTracking()
            .Where(item => item.RecordedAtUtc <= nowUtc && matches.Any(match => match.MatchId == item.MatchId
                && (match.Result == null || match.Result.SalvageUsedDebugCheats != true
                    && (match.Result.Eligibility == null || match.Result.Eligibility == MatchEligibility.Eligible))));
        var connectionCoverage = await db.MatchConnectionEvents.AsNoTracking()
            .Where(item => item.RecordedAtUtc <= nowUtc).MinAsync(item => (DateTime?)item.RecordedAtUtc, ct);
        var eventsInPeriod = connectionEvents.Where(item => item.RecordedAtUtc >= since);
        var eventRows = await eventsInPeriod
            .GroupBy(item => item.Kind)
            .Select(group => new AdminMatchConnectionCount(group.Key, group.Count(),
                group.Select(item => item.MatchId).Distinct().Count()))
            .ToArrayAsync(ct);
        var handoff = await eventsInPeriod
            .Where(item => item.Kind == MatchConnectionKind.HostTransferred || item.Kind == MatchConnectionKind.HandoffSnapshotFailed
                || item.Kind == MatchConnectionKind.HandoffAuthorityRejected || item.Kind == MatchConnectionKind.HandoffRestoreFailed)
            .GroupBy(item => item.MatchId)
            .Select(group => new
            {
                Confirmed = group.Any(item => item.Kind == MatchConnectionKind.HostTransferred),
                ReportedError = group.Any(item => item.Kind != MatchConnectionKind.HostTransferred)
            })
            .GroupBy(_ => 1)
            .Select(group => new AdminHostHandoffEvidence(group.Count(item => item.Confirmed && !item.ReportedError),
                group.Count(item => !item.Confirmed && item.ReportedError),
                group.Count(item => item.Confirmed && item.ReportedError)))
            .SingleOrDefaultAsync(ct) ?? new AdminHostHandoffEvidence(0, 0, 0);
        var disconnects = eventsInPeriod.Where(item => item.Kind == MatchConnectionKind.PlayerDisconnected);
        var disconnected = await disconnects.GroupBy(_ => 1).Select(group => new
        {
            Events = group.Count(), Players = group.Select(item => item.UserId).Distinct().Count()
        }).SingleOrDefaultAsync(ct);

        var recordedDisconnects = await db.MatchPlayerBindings.AsNoTracking()
            .Where(item => item.Participated && item.GameplayDisconnectedMilliseconds > 0
                && matches.Any(match => match.MatchId == item.MatchId
                    && match.StartedAtUtc >= since && match.StartedAtUtc <= nowUtc
                    && (match.Result == null || match.Result.SalvageUsedDebugCheats != true
                        && (match.Result.Eligibility == null || match.Result.Eligibility == MatchEligibility.Eligible))))
            .GroupBy(_ => 1).Select(group => new
            {
                Rows = group.Count(), Milliseconds = group.Sum(item => item.GameplayDisconnectedMilliseconds)
            }).SingleOrDefaultAsync(ct);

        // A reconnect separates incidents so an eventual voluntary exit does not erase a prior disconnect.
        var networkSample = await resultPlayers.Where(player => player.EvidenceComplete == true
                && player.PlayerBinding.Participated && connectionCoverage != null
                && player.MatchResult.StartedAtUtc >= connectionCoverage)
            .Select(player => connectionEvents.Any(disconnect => disconnect.MatchId == player.MatchId
                && disconnect.UserId == player.UserId && disconnect.Kind == MatchConnectionKind.PlayerDisconnected
                && disconnect.RecordedAtUtc >= player.MatchResult.StartedAtUtc
                && disconnect.RecordedAtUtc <= player.MatchResult.EndedAtUtc
                && !connectionEvents.Any(left => left.MatchId == player.MatchId && left.UserId == player.UserId
                    && left.Kind == MatchConnectionKind.PlayerLeft && left.RecordedAtUtc >= player.MatchResult.StartedAtUtc
                    && left.RecordedAtUtc <= player.MatchResult.EndedAtUtc
                    && !connectionEvents.Any(rejoin => rejoin.MatchId == player.MatchId && rejoin.UserId == player.UserId
                        && rejoin.Kind == MatchConnectionKind.PlayerReconnected
                        && (left.RecordedAtUtc < rejoin.RecordedAtUtc && rejoin.RecordedAtUtc < disconnect.RecordedAtUtc
                            || disconnect.RecordedAtUtc < rejoin.RecordedAtUtc && rejoin.RecordedAtUtc < left.RecordedAtUtc)))))
            .GroupBy(_ => 1)
            .Select(group => new { Observed = group.Count(), Disconnected = group.Count(value => value) })
            .SingleOrDefaultAsync(ct);

        var timingHistory = db.MatchClientTimings.AsNoTracking();
        var timingsInPeriod = timingHistory
            .Where(item => item.RecordedAtUtc >= since && item.RecordedAtUtc <= nowUtc
                && matches.Any(match => match.MatchId == item.MatchId
                    && (match.Result == null || match.Result.SalvageUsedDebugCheats != true
                        && (match.Result.Eligibility == null || match.Result.Eligibility == MatchEligibility.Eligible))));
        var timings = await timingsInPeriod
            .GroupBy(item => item.Kind)
            .Select(group => new AdminMatchTimingSummary(group.Key, group.Count(),
                group.Count(item => item.Outcome == MatchClientTimingOutcome.Succeeded && item.FinishedAtUtc <= nowUtc),
                group.Count(item => item.Outcome == MatchClientTimingOutcome.Failed && item.FinishedAtUtc <= nowUtc),
                group.Count(item => item.Outcome == MatchClientTimingOutcome.Cancelled && item.FinishedAtUtc <= nowUtc),
                group.Count(item => item.Outcome == null || item.FinishedAtUtc > nowUtc),
                group.Where(item => item.Outcome == MatchClientTimingOutcome.Succeeded && item.FinishedAtUtc <= nowUtc)
                    .Select(item => item.UserId).Distinct().Count(),
                group.Where(item => item.Outcome == MatchClientTimingOutcome.Succeeded && item.FinishedAtUtc <= nowUtc)
                    .Average(item => (double?)item.DurationMilliseconds))).ToArrayAsync(ct);
        var reconnectBreakdown = await ReadReconnectBreakdownAsync(timingsInPeriod, matches, nowUtc, ct);

        var participants = db.MatchPlayerBindings.AsNoTracking().Where(item => item.Participated
            && productionMatches.Any(match => match.MatchId == item.MatchId && match.StartedAtUtc != null
                && (match.Result == null || match.Result.SalvageUsedDebugCheats != true
                    && (match.Result.Eligibility == null || match.Result.Eligibility == MatchEligibility.Eligible))));
        var activity = await ReadMapActivityAsync(db, participants, difficultyMatches, map, since, nowUtc, ct);
        var replay = await MatchJourneyReport.ReadReplayAsync(resultPlayers, participants, nowUtc, ct);
        var (departures, departureTiming, replayAfterMatch, byMode, byDifficulty, afterLeaving, departureRate) =
            await MatchJourneyReport.ReadDeparturesAsync(participants,
                participants.Where(item => matches.Any(match => match.MatchId == item.MatchId)),
                resultPlayers, db.MatchConnectionEvents.AsNoTracking(),
                db.AdminModerationActions.AsNoTracking().Where(action => action.Action == "KICK_PLAYER"),
                timingHistory.Where(item => item.Kind == MatchClientTimingKind.Reconnect), since, nowUtc, ct);

        return new AdminMatchAnalyticsResponse(first, today,
            connectionCoverage is { } firstRecorded ? DateOnly.FromDateTime(firstRecorded.AddHours(7)) : null,
            resultRows, eventRows, gameplay, new AdminDisconnectSummary(disconnected?.Events ?? 0,
                disconnected?.Players ?? 0, recordedDisconnects?.Rows ?? 0, recordedDisconnects?.Milliseconds ?? 0,
                networkSample?.Observed ?? 0, networkSample?.Disconnected ?? 0), timings,
            new AdminMatchParticipationSummary(participation?.Players ?? 0, participation?.Participations ?? 0,
                participation?.SingleMatchPlayers ?? 0, teamSizes), replay, departures, activity, replayAfterMatch,
            departureTiming, byMode, byDifficulty, afterLeaving, departureRate, handoff, reconnectBreakdown);
    }

    private static async Task<AdminReconnectBreakdownRow[]> ReadReconnectBreakdownAsync(
        IQueryable<MatchClientTiming> timings, IQueryable<MatchAuthorityBinding> matches, DateTime through, CancellationToken ct)
    {
        var attempts =
            from item in timings
            join match in matches on item.MatchId equals match.MatchId
            where item.Kind == MatchClientTimingKind.Reconnect
            let outcome = item.FinishedAtUtc <= through ? item.Outcome : null
            select new
            {
                match.MapId, match.Difficulty, Outcome = outcome,
                Milliseconds = outcome == MatchClientTimingOutcome.Succeeded ? item.DurationMilliseconds : null
            };
        var buckets = await attempts.GroupBy(item => new { item.MapId, item.Difficulty, item.Outcome, item.Milliseconds })
            .Select(group => new { group.Key.MapId, group.Key.Difficulty, group.Key.Outcome, group.Key.Milliseconds, Count = group.Count() })
            .ToArrayAsync(ct);

        return buckets.GroupBy(bucket => (bucket.MapId, bucket.Difficulty)).Select(group =>
        {
            var durations = group.Where(bucket => bucket.Milliseconds.HasValue)
                .OrderBy(bucket => bucket.Milliseconds).Select(bucket => (bucket.Milliseconds!.Value, bucket.Count)).ToArray();
            var samples = durations.Sum(bucket => bucket.Count);
            return new AdminReconnectBreakdownRow(group.Key.MapId, group.Key.Difficulty,
                group.Where(row => row.Outcome == MatchClientTimingOutcome.Succeeded).Sum(row => row.Count),
                group.Where(row => row.Outcome == MatchClientTimingOutcome.Failed).Sum(row => row.Count),
                group.Where(row => row.Outcome == MatchClientTimingOutcome.Cancelled).Sum(row => row.Count),
                group.Where(row => row.Outcome == null).Sum(row => row.Count), samples,
                DurationPercentile(durations, samples, .50), DurationPercentile(durations, samples, .95));
        }).ToArray();
    }

    private static int? DurationPercentile((int Milliseconds, int Count)[] durations, int samples, double percentile)
    {
        var rank = (int)Math.Ceiling(samples * percentile);
        foreach (var duration in durations)
        {
            rank -= duration.Count;
            if (rank <= 0) return duration.Milliseconds;
        }
        return null;
    }

    private static async Task<AdminMapActivity> ReadMapActivityAsync(AppDbContext db, IQueryable<MatchPlayerBinding> participants,
        IQueryable<MatchAuthorityBinding> matches, string? map, DateTime since, DateTime now, CancellationToken ct)
    {
        var knownMaps = MatchContentCatalog.Entries.Select(entry => entry.Map).Append(MatchContentCatalog.SalvageMap).ToArray();
        var starts = matches.Where(match => knownMaps.Contains(match.MapId)
            && match.StartedAtUtc >= since && match.StartedAtUtc <= now
            && (match.Result == null || match.Result.SalvageUsedDebugCheats != true
                && (match.Result.Eligibility == null || match.Result.Eligibility == MatchEligibility.Eligible)));
        var eligibleResults = db.MatchResults.AsNoTracking().Where(MatchEligibility.ForProductionResults);
        var volumes = await starts
            .Select(match => new
            {
                match.MapId, match.Difficulty, End = match.EndedAtUtc ?? (DateTime?)match.Result!.EndedAtUtc,
                HasResult = eligibleResults.Any(result => result.MatchId == match.MatchId && result.EndedAtUtc <= now)
            })
            .GroupBy(match => new { match.MapId, match.Difficulty })
            .Select(group => new
            {
                group.Key.MapId, group.Key.Difficulty, Started = group.Count(),
                Ended = group.Count(match => match.End != null && match.End <= now),
                WithResult = group.Count(match => match.End != null && match.End <= now && match.HasResult)
            })
            .ToArrayAsync(ct);

        var scopedStarts = map == null ? starts : starts.Where(match => match.MapId == map);
        var dailyVolumes = await scopedStarts
            .GroupBy(match => match.StartedAtUtc!.Value.AddHours(7).Date)
            .Select(group => new { Day = group.Key, Started = group.Count() })
            .OrderBy(row => row.Day).ToArrayAsync(ct);
        var startsByDay = dailyVolumes.Select(row => new AdminMatchStartDay(DateOnly.FromDateTime(row.Day), row.Started))
            .ToArray();
        var players = db.MatchPlayerBindings.AsNoTracking().Where(player => player.Participated
            && scopedStarts.Any(match => match.MatchId == player.MatchId));
        var playerCounts = await players.GroupBy(player => player.Match!.MapId)
            .Select(group => new { MapId = group.Key, Players = group.Select(player => player.UserId).Distinct().Count() })
            .ToArrayAsync(ct);
        var startsByPlayer = players.GroupBy(player => player.UserId).Select(group => group.Count());
        var playerTotals = await startsByPlayer.GroupBy(_ => 1)
            .Select(group => new { Players = group.Count(), SingleStartPlayers = group.Count(count => count == 1) })
            .SingleOrDefaultAsync(ct);
        var secondMatches =
            from userId in players.Select(player => player.UserId).Distinct()
            from second in participants.Where(player => player.UserId == userId && player.Match!.StartedAtUtc <= now)
                .OrderBy(player => player.Match!.StartedAtUtc).ThenBy(player => player.MatchId)
                .Skip(1).Take(1)
            where scopedStarts.Any(match => match.MatchId == second.MatchId)
            select userId;
        var secondMatchPlayers = await secondMatches.CountAsync(ct);
        var scopedVolumes = volumes.Where(row => map == null || row.MapId == map).ToArray();
        var startsByMode = scopedVolumes.GroupBy(row => new
            {
                Mode = MatchContentCatalog.IsSalvage(row.MapId) ? "SALVAGE"
                    : MatchContentCatalog.Entries.FirstOrDefault(entry => entry.Map == row.MapId)?.Mode,
                Difficulty = MatchContentCatalog.Difficulties.Contains(row.Difficulty ?? string.Empty) ? row.Difficulty : null
            })
            .Select(group => new AdminMatchStartCount(group.Key.Mode, group.Key.Difficulty, group.Sum(row => row.Started)))
            .ToArray();
        var startsWithDifficulty = volumes.Where(row => row.Difficulty != null
            && MatchContentCatalog.Difficulties.Contains(row.Difficulty)).ToArray();
        var totalsByDifficulty = startsWithDifficulty.GroupBy(row => row.Difficulty!)
            .ToDictionary(group => group.Key, group => group.Sum(row => row.Started));
        var startsByMapAndDifficulty = startsWithDifficulty.Where(row => map == null || row.MapId == map)
            .Select(row => new AdminMapDifficultyShare(row.MapId!, row.Difficulty!, row.Started,
                totalsByDifficulty[row.Difficulty!])).ToArray();
        return new AdminMapActivity(volumes.Sum(row => row.Started), playerTotals?.Players ?? 0,
            playerTotals?.SingleStartPlayers ?? 0, secondMatchPlayers,
            scopedVolumes.GroupBy(row => row.MapId).Select(group => new AdminMapActivityRow(group.Key,
                group.Sum(row => row.Started), playerCounts.FirstOrDefault(item => item.MapId == group.Key)?.Players ?? 0,
                group.Sum(row => row.Ended), group.Sum(row => row.WithResult))).ToArray(), startsByMode, startsByDay, startsByMapAndDifficulty);
    }
}
