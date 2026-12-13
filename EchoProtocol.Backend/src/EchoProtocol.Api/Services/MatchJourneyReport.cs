using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

internal static class MatchJourneyReport
{
    private static AdminMapReplayRow[] MapReplay(IEnumerable<(string PreviousMap, string? NextMap, int? Seconds)> pairs)
    {
        var expeditionMaps = MatchContentCatalog.Entries.Where(entry => entry.Mode == "EXPEDITION")
            .Select(entry => entry.Map).ToArray();
        var knownMaps = MatchContentCatalog.Entries.Select(entry => entry.Map).Append(MatchContentCatalog.SalvageMap).ToArray();
        var buckets = pairs.GroupBy(pair => new { pair.PreviousMap, pair.Seconds })
            .Select(group => new
            {
                Map = group.Key.PreviousMap, group.Key.Seconds, Count = group.Count(),
                KnownNextMap = group.Count(pair => knownMaps.Contains(pair.NextMap)),
                SameMap = group.Count(pair => knownMaps.Contains(pair.NextMap) && pair.PreviousMap == pair.NextMap),
                KnownNextMode = group.Count(pair => knownMaps.Contains(pair.PreviousMap) && knownMaps.Contains(pair.NextMap)),
                SameMode = group.Count(pair => knownMaps.Contains(pair.NextMap)
                    && (pair.PreviousMap == pair.NextMap
                        || expeditionMaps.Contains(pair.PreviousMap) && expeditionMaps.Contains(pair.NextMap)))
            }).ToArray();

        return buckets.GroupBy(bucket => bucket.Map).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group =>
        {
            var elapsed = group.Where(bucket => bucket.Seconds.HasValue)
                .Select(bucket => (bucket.Seconds!.Value, bucket.Count)).ToArray();
            var replayed = elapsed.Sum(bucket => bucket.Count);
            var medianSeconds = MedianSeconds(elapsed);
            return new AdminMapReplayRow(group.Key, group.Sum(bucket => bucket.Count), replayed,
                group.Sum(bucket => bucket.KnownNextMap), group.Sum(bucket => bucket.SameMap),
                group.Sum(bucket => bucket.KnownNextMode), group.Sum(bucket => bucket.SameMode), medianSeconds,
                replayed == 0 ? null : (double)elapsed.Sum(bucket => (long)bucket.Item1 * bucket.Count) / replayed);
        }).ToArray();
    }

    public static async Task<(AdminMapDepartureRow[] Departures, AdminDepartureTiming Timing, AdminReplayAfterMatchRow[] Replay,
        AdminDepartureBreakdownRow[] ByMode, AdminDepartureBreakdownRow[] ByDifficulty, AdminSevenDayReturn AfterLeaving,
        AdminDepartureRate Rate, AdminMapReplayRow[] MapReplay)>
        ReadDeparturesAsync(IQueryable<MatchPlayerBinding> allParticipants, IQueryable<MatchPlayerBinding> participants,
            IQueryable<MatchResultPlayer> resultPlayers, IQueryable<MatchConnectionEvent> history,
            IQueryable<AdminModerationAction> kickActions, IQueryable<MatchClientTiming> reconnectAttempts,
            DateTime fromUtc, DateTime through, CancellationToken ct)
    {
        var endedPlayers =
            from player in participants
            let end = player.Match!.EndedAtUtc ?? (DateTime?)player.ResultPlayer!.MatchResult.EndedAtUtc
            where player.Match!.MapId != null && end >= fromUtc && end <= through
            select new
            {
                player.MatchId, player.UserId, player.Match!.MapId, player.Match.Difficulty, player.Match.StartedAtUtc, EndedAtUtc = end,
                player.KickedAtUtc, FlagDisconnected = player.ResultPlayer != null && player.ResultPlayer.Disconnected,
                HasResult = resultPlayers.Any(result => result.MatchId == player.MatchId && result.UserId == player.UserId)
            };
        var signals =
            from item in history
            join player in endedPlayers on new { item.MatchId, item.UserId } equals new { player.MatchId, player.UserId }
            where item.RecordedAtUtc >= player.StartedAtUtc && item.RecordedAtUtc <= player.EndedAtUtc
                && (item.Kind == MatchConnectionKind.PlayerLeft || item.Kind == MatchConnectionKind.PlayerDisconnected
                    || item.Kind == MatchConnectionKind.PlayerReconnected)
            group item by new { item.MatchId, item.UserId } into groupByPlayer
            select new
            {
                groupByPlayer.Key.MatchId, groupByPlayer.Key.UserId,
                LastReturn = groupByPlayer.Where(item => item.Kind == MatchConnectionKind.PlayerReconnected)
                    .Max(item => (DateTime?)item.RecordedAtUtc),
                LastLeft = groupByPlayer.Where(item => item.Kind == MatchConnectionKind.PlayerLeft)
                    .Max(item => (DateTime?)item.RecordedAtUtc),
                LastDisconnect = groupByPlayer.Where(item => item.Kind == MatchConnectionKind.PlayerDisconnected)
                    .Max(item => (DateTime?)item.RecordedAtUtc)
            };
        var endedQuery =
            from player in endedPlayers
            join signal in signals on new { player.MatchId, player.UserId } equals new { signal.MatchId, signal.UserId }
                into matches
            from signal in matches.DefaultIfEmpty()
            let lastReturn = signal!.LastReturn
            let kickRequested = player.KickedAtUtc != null && player.KickedAtUtc >= player.StartedAtUtc
                && player.KickedAtUtc <= player.EndedAtUtc && (lastReturn == null || player.KickedAtUtc > lastReturn)
            let removed = kickRequested && kickActions.Any(action =>
                action.TargetId == player.MatchId && action.TargetUserId == player.UserId
                && action.CreatedAtUtc >= player.StartedAtUtc && action.CreatedAtUtc <= player.EndedAtUtc
                && action.HostExecutedAtUtc >= action.CreatedAtUtc
                && action.HostExecutedAtUtc <= through)
            let voluntary = signal.LastLeft != null && (lastReturn == null || signal.LastLeft > lastReturn)
            let disconnected = signal.LastDisconnect != null && (lastReturn == null || signal.LastDisconnect > lastReturn)
            let unclear = lastReturn == null && player.FlagDisconnected
            select new
            {
                player.MatchId, player.UserId, player.MapId, player.Difficulty, player.StartedAtUtc, LeftAt = signal.LastLeft,
                player.EndedAtUtc, LastDisconnect = signal.LastDisconnect, PendingRemoval = kickRequested && !removed,
                Removed = removed, Voluntary = voluntary, Disconnected = disconnected, Unclear = unclear,
                player.HasResult, player.FlagDisconnected
            };

        // Reuse one compact row per participation. Repeating endedQuery in each aggregate
        // otherwise expands the same event joins and moderation checks many times in SQL.
        var ended = await endedQuery.Select(item => new
        {
            item.MatchId, item.UserId, item.MapId, item.Difficulty, item.StartedAtUtc, item.LeftAt,
            item.LastDisconnect, item.PendingRemoval, item.Removed, item.Voluntary, item.Disconnected,
            item.Unclear, item.HasResult, item.FlagDisconnected,
            FailedReconnect = item.LastDisconnect != null
                && reconnectAttempts.Where(attempt => attempt.MatchId == item.MatchId && attempt.UserId == item.UserId
                    && attempt.RecordedAtUtc <= item.EndedAtUtc
                    && (attempt.RecordedAtUtc >= item.LastDisconnect || attempt.FinishedAtUtc >= item.LastDisconnect))
                    .OrderByDescending(attempt => attempt.RecordedAtUtc).ThenByDescending(attempt => attempt.AttemptId)
                    .Select(attempt => attempt.Outcome == MatchClientTimingOutcome.Failed
                        && attempt.FinishedAtUtc >= item.LastDisconnect && attempt.FinishedAtUtc <= item.EndedAtUtc)
                    .FirstOrDefault()
        }).ToArrayAsync(ct);
        var reasons = ended.GroupBy(item => new { item.MapId, item.Difficulty })
            .Select(group => new
            {
                group.Key.MapId, group.Key.Difficulty,
                Voluntary = group.Count(item => !item.Removed && item.Voluntary),
                NotReconnected = group.Count(item => !item.Removed && !item.Voluntary && item.Disconnected),
                Removed = group.Count(item => item.Removed),
                Unclear = group.Count(item => !item.Removed && !item.Voluntary && !item.Disconnected && item.Unclear),
                PendingRemoval = group.Count(item => item.PendingRemoval),
                AfterFailedReconnect = group.Count(item => item.HasResult && item.FlagDisconnected
                    && !item.Removed && !item.Voluntary && item.Disconnected
                    && item.FailedReconnect)
            })
            .ToArray();
        var departures = reasons.GroupBy(row => row.MapId)
            .Select(group => new AdminMapDepartureRow(group.Key, group.Sum(row => row.Voluntary),
                group.Sum(row => row.NotReconnected), group.Sum(row => row.Removed), group.Sum(row => row.Unclear),
                group.Sum(row => row.PendingRemoval), group.Sum(row => row.AfterFailedReconnect)))
            .ToArray();
        var byMode = reasons.GroupBy(row => MatchContentCatalog.IsSalvage(row.MapId) ? "SALVAGE"
            : MatchContentCatalog.Entries.FirstOrDefault(entry => entry.Map == row.MapId)?.Mode)
            .Select(group => new AdminDepartureBreakdownRow(group.Key, group.Sum(row => row.Voluntary),
                group.Sum(row => row.NotReconnected), group.Sum(row => row.Removed), group.Sum(row => row.Unclear),
                group.Sum(row => row.PendingRemoval), group.Sum(row => row.AfterFailedReconnect)))
            .ToArray();
        var byDifficulty = reasons.GroupBy(row => row.Difficulty)
            .Select(group => new AdminDepartureBreakdownRow(group.Key, group.Sum(row => row.Voluntary),
                group.Sum(row => row.NotReconnected), group.Sum(row => row.Removed), group.Sum(row => row.Unclear),
                group.Sum(row => row.PendingRemoval), group.Sum(row => row.AfterFailedReconnect)))
            .ToArray();

        var rate = ended.Where(item => item.HasResult).Select(item => new
            {
                item.UserId,
                Departed = item.FlagDisconnected && !item.Removed && (item.Voluntary || item.Disconnected),
                Unclear = item.FlagDisconnected && !item.Removed && !item.Voluntary && !item.Disconnected
            })
            .GroupBy(_ => 1)
            .Select(group => new AdminDepartureRate(group.Count(item => !item.Unclear), group.Count(item => item.Departed),
                group.Where(item => item.Departed).Select(item => item.UserId).Distinct().Count(),
                group.Count(item => item.Unclear)))
            .SingleOrDefault() ?? new AdminDepartureRate(0, 0, 0, 0);

        var confirmedLeaves = ended.Where(item => item.Voluntary && !item.Removed);
        var scopedVoluntary = confirmedLeaves.Where(item => item.LeftAt >= fromUtc);
        var leavesByMatch = confirmedLeaves.ToLookup(item => item.MatchId);
        var timed = scopedVoluntary.Select(item => new
        {
            Seconds = (int)Math.Floor((item.LeftAt!.Value - item.StartedAtUtc!.Value).TotalSeconds),
            AfterTeammate = leavesByMatch[item.MatchId].Any(teammate => teammate.UserId != item.UserId
                && teammate.LeftAt < item.LeftAt && teammate.LeftAt >= item.LeftAt!.Value.AddMinutes(-5))
        });
        var buckets = timed.GroupBy(item => item.Seconds).Select(group => new
        {
            Seconds = group.Key, Count = group.Count(), AfterTeammate = group.Count(item => item.AfterTeammate)
        }).ToArray();
        var timing = new AdminDepartureTiming(buckets.Sum(bucket => bucket.Count),
            buckets.Where(bucket => bucket.Seconds < 300).Sum(bucket => bucket.Count),
            buckets.Sum(bucket => bucket.AfterTeammate),
            MedianSeconds(buckets.Select(bucket => (bucket.Seconds, bucket.Count)).ToArray()));

        var earlyExits = ended.Where(item => item.Voluntary || item.Removed || item.Disconnected)
            .Select(item => (item.MatchId, item.UserId)).ToHashSet();
        var completed = await resultPlayers
            .Select(player => new
            {
                player.MatchId, player.UserId, At = player.MatchResult.EndedAtUtc,
                player.Disconnected, player.MatchResult.Match.MapId,
                Outcome = player.MatchResult.Outcome == MatchOutcome.WIN ? "WIN" : "LOSE"
            }).ToArrayAsync(ct);
        var finished = completed.Where(player => !player.Disconnected && !earlyExits.Contains((player.MatchId, player.UserId)))
            .Select(item => new { item.MatchId, item.UserId, item.At, item.Outcome });
        var left = scopedVoluntary.Select(item => new
        {
            item.MatchId, item.UserId, At = item.LeftAt!.Value, Outcome = "LEFT"
        });
        var lostConnection = ended.Where(item => item.HasResult && item.FlagDisconnected
                && !item.Removed && !item.Voluntary && item.Disconnected && item.LastDisconnect >= fromUtc)
            .Select(item => new
            {
                item.MatchId, item.UserId, At = item.LastDisconnect!.Value, Outcome = "DISCONNECTED"
            });
        var matureThrough = through.AddHours(-24);
        // A return can be on a different map or difficulty. Only fetch starts inside the observation window.
        var starts = await allParticipants
            .Where(player => player.Match!.StartedAtUtc >= fromUtc && player.Match.StartedAtUtc <= through)
            .Select(player => new { player.UserId, player.MatchId, player.Match!.MapId, At = player.Match.StartedAtUtc!.Value })
            .ToArrayAsync(ct);
        var byPlayer = starts.GroupBy(item => item.UserId)
            .ToDictionary(group => group.Key, group => group.Select(x => (x.At, x.MatchId, x.MapId)).Order().ToArray());

        // Share the ordered starts across all return windows instead of repeating a correlated query per result.
        (DateTime At, string? Map)? NextStart(Guid user, DateTime from, DateTime until, Guid? exclude)
        {
            if (!byPlayer.TryGetValue(user, out var history)) return null;
            var index = Array.BinarySearch(history, (from, Guid.Empty, (string?)null));
            for (var i = index < 0 ? ~index : index; i < history.Length && history[i].At <= until; i++)
                if (history[i].MatchId != exclude) return (history[i].At, history[i].MapId);
            return null;
        }
        bool Returned(Guid user, DateTime from, DateTime until, Guid? exclude = null) =>
            NextStart(user, from, until, exclude).HasValue;

        var mapReplay = MapReplay(completed.Where(item => item.At <= matureThrough && item.MapId != null)
            .Select(item =>
            {
                var next = NextStart(item.UserId, item.At, item.At.AddHours(24), item.MatchId);
                int? seconds = next.HasValue ? (int)Math.Floor((next.Value.At - item.At).TotalSeconds) : null;
                return (item.MapId!, next?.Map, seconds);
            }));

        var replay = finished.Concat(left).Concat(lostConnection).Where(item => item.At <= matureThrough)
            .Select(item => new
            {
                item.Outcome, item.UserId,
                PlayedAgain = Returned(item.UserId, item.At, item.At.AddHours(24), item.MatchId)
            })
            .GroupBy(item => item.Outcome)
            .Select(group => new AdminReplayAfterMatchRow(group.Key, group.Count(), group.Count(item => item.PlayedAgain),
                group.Select(item => item.UserId).Distinct().Count(),
                group.Where(item => item.PlayedAgain).Select(item => item.UserId).Distinct().Count()))
            .ToArray();
        var sevenDaysMatureThrough = through.AddDays(-7);
        var lastObservedLeaves = scopedVoluntary.Where(item => item.LeftAt <= sevenDaysMatureThrough)
            .GroupBy(item => item.UserId).Select(group => new
            {
                UserId = group.Key, LeftAt = group.Max(item => item.LeftAt)!.Value
            });
        var observed = lastObservedLeaves.ToArray();
        var afterLeaving = new AdminSevenDayReturn(observed.Length,
            observed.Count(item => !Returned(item.UserId, item.LeftAt.AddTicks(1), item.LeftAt.AddDays(7))));
        return (departures, timing, replay, byMode, byDifficulty, afterLeaving, rate, mapReplay);
    }

    private static double? MedianSeconds((int Seconds, int Count)[] buckets)
    {
        var total = buckets.Sum(bucket => bucket.Count);
        if (total == 0) return null;

        var leftRank = (total - 1) / 2;
        var rightRank = total / 2;
        var seen = 0;
        double median = 0;
        foreach (var bucket in buckets.OrderBy(bucket => bucket.Seconds))
        {
            var through = seen + bucket.Count;
            if (seen <= leftRank && leftRank < through) median += bucket.Seconds / 2d;
            if (seen <= rightRank && rightRank < through) return median + bucket.Seconds / 2d;
            seen = through;
        }

        return median;
    }
}
