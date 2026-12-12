using EchoProtocol.Api.Data;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.DTOs.Auth;
using EchoProtocol.Api.Entities;
using Microsoft.EntityFrameworkCore;

namespace EchoProtocol.Api.Services;

public static class GameQualityReport
{
    private sealed class PingPercentileRow
    {
        public string? Version { get; set; }
        public Guid? BuildId { get; set; }
        public long Samples { get; set; }
        public int? Milliseconds { get; set; }
        public AdminPingPercentile? Result => Milliseconds is { } value ? new(value, Samples) : null;
    }

    // Called within the heartbeat transaction with the account row already locked.
    public static async Task ObserveAsync(AppDbContext db, Guid userId, Guid sessionId, GameQualityWindowRequest sample,
        DateTime utc, CancellationToken ct)
    {
        if (await db.GameClientQualityWindows.AnyAsync(item => item.UserId == userId
            && (item.RecordedAtUtc >= utc.AddSeconds(-15)
                || item.SessionId == sessionId && item.WindowId == sample.WindowId), ct))
            return;

        db.GameClientQualityWindows.Add(new GameClientQualityWindow
        {
            UserId = userId, SessionId = sessionId, WindowId = sample.WindowId, BuildId = sample.BuildId,
            Version = sample.Version!, RecordedAtUtc = utc, HostFrames = sample.HostFrames,
            HostMilliseconds = sample.HostMilliseconds, ClientFrames = sample.ClientFrames,
            ClientMilliseconds = sample.ClientMilliseconds, PingSamples = sample.PingSamples,
            PingMilliseconds = sample.PingMilliseconds, PingValues = sample.PingValues, JoinAttempts = sample.JoinAttempts,
            JoinFailures = sample.JoinFailures, CreateFailures = sample.CreateFailures,
            MatchInterruptions = sample.MatchInterruptions, ReconnectFailures = sample.ReconnectFailures
        });
    }

    public static async Task<AdminGameQualityResponse> ReadAsync(AppDbContext db, DateTime now, int days,
        string? version, CancellationToken ct, Guid? build = null)
    {
        var from = DateOnly.FromDateTime(now.AddHours(7)).AddDays(1 - days);
        var since = from.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-7);
        var windows = db.GameClientQualityWindows.AsNoTracking()
            .Where(item => item.RecordedAtUtc >= since && item.RecordedAtUtc <= now);
        var versions = await windows.Select(item => item.Version).Distinct().OrderBy(item => item).ToArrayAsync(ct);
        if (version != null) windows = windows.Where(item => item.Version == version);
        if (build.HasValue) windows = windows.Where(item => item.BuildId == build.Value);
        var grouped = await windows.GroupBy(item => new { item.Version, item.BuildId })
            .OrderByDescending(group => group.Max(item => item.RecordedAtUtc)).ThenBy(group => group.Key.BuildId)
            .Select(group => new AdminGameQualityBuild(group.Key.Version, group.Key.BuildId,
                group.Select(item => item.UserId).Distinct().Count(), group.Count(),
                group.Sum(item => (long)item.HostFrames), group.Sum(item => (long)item.HostMilliseconds),
                group.Sum(item => (long)item.ClientFrames), group.Sum(item => (long)item.ClientMilliseconds),
                group.Sum(item => (long)item.PingSamples), group.Sum(item => (long)item.PingMilliseconds),
                group.Sum(item => (long)item.JoinAttempts), group.Sum(item => (long)item.JoinFailures),
                group.Sum(item => (long)item.CreateFailures), group.Sum(item => (long)item.MatchInterruptions),
                group.Sum(item => (long)item.ReconnectFailures), group.Max(item => item.RecordedAtUtc))).ToArrayAsync(ct);
        var versionFilter = version ?? string.Empty;
        var buildFilter = build ?? Guid.Empty;
        var ping = await db.Database.SqlQuery<PingPercentileRow>($"""
            SELECT w."Version", w."BuildId", count(*) AS "Samples",
                   percentile_disc(0.95) WITHIN GROUP (ORDER BY sample."Milliseconds") AS "Milliseconds"
            FROM "GameClientQualityWindows" w
            CROSS JOIN LATERAL unnest(w."PingValues") AS sample("Milliseconds")
            WHERE w."RecordedAtUtc" >= {since} AND w."RecordedAtUtc" <= {now}
              AND ({versionFilter} = '' OR w."Version" = {versionFilter})
              AND ({buildFilter} = {Guid.Empty} OR w."BuildId" = {buildFilter})
            GROUP BY GROUPING SETS ((w."Version", w."BuildId"), ())
            """).ToArrayAsync(ct);
        var byBuild = ping.Where(row => row.BuildId.HasValue)
            .ToDictionary(row => (row.Version, row.BuildId!.Value), row => row.Result);
        var builds = grouped.Select(row => row with { PingP95 = byBuild.GetValueOrDefault((row.Version, row.BuildId)) })
            .ToArray();
        return new(from, await windows.Select(item => item.UserId).Distinct().CountAsync(ct), versions, builds,
            ping.Single(row => !row.BuildId.HasValue).Result);
    }
}
