using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Data.Telemetry;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EchoProtocol.Api.Services;

public sealed class MatchProfilePostProcessingWorker(
    IServiceScopeFactory scopes, TimeProvider clock, ILogger<MatchProfilePostProcessingWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessOneAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogError(exception, "Match profile post-processing poll failed"); }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }

    private async Task ProcessOneAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;

        var missing = await MatchEligibility.ForProfileResults(db.MatchResults.AsNoTracking())
            .Where(result => result.Eligibility == MatchEligibility.Eligible &&
                result.Match.Status == MatchAuthorityStatus.Ended &&
                !db.MatchProfileProcessingJobs.Any(job => job.MatchId == result.MatchId))
            .OrderBy(result => result.SubmittedAtUtc).Select(result => result.MatchId)
            .Take(10).ToListAsync(ct);
        if (missing.Count > 0)
        {
            var version = (await ProfileTuningService.LatestAsync(db, ct))?.Version;
            foreach (var matchId in missing)
                db.MatchProfileProcessingJobs.Add(new MatchProfileProcessingJob
                    { MatchId = matchId, NextAttemptAtUtc = now, ProfileTuningVersion = version });
            await db.SaveChangesAsync(ct);
        }

        var job = await db.MatchProfileProcessingJobs.AsNoTracking()
            .Where(item => item.Status == "PENDING" && item.NextAttemptAtUtc <= now
                || item.Status == "PROCESSING" && item.LeaseExpiresAtUtc < now)
            .OrderBy(item => item.NextAttemptAtUtc).FirstOrDefaultAsync(ct);
        if (job is null) return;
        var leaseUntil = now.AddMinutes(2);
        var claimed = await db.MatchProfileProcessingJobs
            .Where(item => item.MatchId == job.MatchId
                && (item.Status == "PENDING" && item.NextAttemptAtUtc <= now
                    || item.Status == "PROCESSING" && item.LeaseExpiresAtUtc < now))
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Status, "PROCESSING")
                .SetProperty(item => item.Attempts, item => item.Attempts + 1)
                .SetProperty(item => item.LeaseExpiresAtUtc, leaseUntil), ct);
        if (claimed == 0) return;

        DateTime? deadline = null;
        try
        {
            var repository = scope.ServiceProvider.GetRequiredService<ITelemetryEventRepository>();
            var tuning = scope.ServiceProvider.GetRequiredService<ProfileTuningService>();
            var result = await db.MatchResults.AsNoTracking().SingleOrDefaultAsync(item => item.MatchId == job.MatchId, ct);
            var match = await db.MatchAuthorityBindings.AsNoTracking().SingleOrDefaultAsync(item => item.MatchId == job.MatchId, ct);
            if (result is not null && match?.Status == MatchAuthorityStatus.Ended)
            {
                result.Match = match;
                if (!MatchEligibility.ContributesToProfiles(result))
                {
                    await FinishAsync(db, job.MatchId, leaseUntil, "INELIGIBLE", ct);
                    return;
                }
            }
            if (result is null || match?.Status != MatchAuthorityStatus.Ended)
            {
                await RetryAsync(db, job.MatchId, leaseUntil, job.Attempts + 1,
                    result is null ? "MATCH_RESULT_PENDING" : "MATCH_AUTHORITY_PENDING", ct);
                return;
            }

            var settings = scope.ServiceProvider.GetService<IOptions<MatchAuthoritySettings>>()?.Value ?? new MatchAuthoritySettings();
            deadline = match.EndedAtUtc?.AddHours(settings.TelemetryDelegationRetentionHours);
            var events = await repository.LoadAcceptedMatchEventsAsync(job.MatchId, ct);
            var (issue, _) = await tuning.CheckSourceAsync(job.MatchId, events, ct);
            if (issue == "PROFILE_INELIGIBLE")
            {
                await FinishAsync(db, job.MatchId, leaseUntil, "INELIGIBLE", ct);
                return;
            }
            if (issue is null)
            {
                // Commit all player scores, the team projection and the lease transition together.
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                issue = await ApplyMatchAsync(scope.ServiceProvider, db, repository, tuning, job.MatchId,
                    job.ProfileTuningVersion, events, ct);
                if (issue is null)
                {
                    if (await FinishAsync(db, job.MatchId, leaseUntil, "COMPLETED", ct) == 1)
                        await tx.CommitAsync(ct);
                    return;
                }
            }

            var retryUntil = issue is "TERMINAL_TELEMETRY_MISSING" or "START_TELEMETRY_MISSING" or "PROFILE_STREAM_INCOMPLETE"
                or ErrorCodes.TeamProfileSourceChanged or ErrorCodes.AIProfileSourceChanged ? deadline : null;
            await RetryAsync(db, job.MatchId, leaseUntil, job.Attempts + 1, issue, ct, retryUntil);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "Profile post-processing failed for match {MatchId}", job.MatchId);
            var transient = exception is TimeoutException or MongoDB.Driver.MongoConnectionException
                or System.Data.Common.DbException { IsTransient: true };
            await RetryAsync(db, job.MatchId, leaseUntil, job.Attempts + 1, exception.GetType().Name, ct,
                transient ? deadline : null);
        }
    }

    private async Task<string?> ApplyMatchAsync(IServiceProvider services, AppDbContext db, ITelemetryEventRepository repository,
        ProfileTuningService tuning, Guid matchId, string? pin, IReadOnlyList<TelemetryEventDocument> events, CancellationToken ct)
    {
        var users = await db.MatchPlayerBindings.AsNoTracking().Where(item => item.MatchId == matchId)
            .Select(item => item.UserId).Distinct().OrderBy(userId => userId).ToListAsync(ct);
        foreach (var userId in users)
        {
            var lineage = await db.PlayerAIProfiles.AsNoTracking().Where(x => x.UserId == userId)
                .Select(x => new { x.AlphaConfigVersion }).SingleOrDefaultAsync(ct);
            var policyVersion = await ProfileTuningService.ReadAsync(db, lineage == null
                ? pin : lineage.AlphaConfigVersion, ct);
            var policy = policyVersion is not null ? tuning.PlayerPolicy(policyVersion)
                : lineage?.AlphaConfigVersion == "DEV_PROFILE_ALPHA_V1" ? LegacyDevelopmentPlayerPolicy
                : services.GetRequiredService<IPlayerAIProfilePolicy>();
            var updater = new PlayerAIProfileUpdater(db, new MatchTelemetryAggregator(db, repository, policy), policy, clock);
            var updated = await updater.ProcessAsync(matchId, userId, ct);
            if (!updated.IsSuccess) return updated.ErrorCode ?? "PLAYER_PROFILE_PENDING";
        }
        var teamVersion = await ProfileTuningService.ReadAsync(db, pin, ct);
        var teamPolicy = teamVersion is null ? services.GetRequiredService<ITeamProfilePolicy>()
            : tuning.TeamPolicy(teamVersion);
        var team = await new TeamProfileService(db, repository, teamPolicy, clock).ProcessAsync(matchId, ct);
        if (!team.IsSuccess || team.Data is null) return team.ErrorCode ?? "TEAM_PROFILE_PENDING";
        if (team.Data.ProcessingStatus != TeamProfileProcessingStatus.Processed) return "TEAM_PROFILE_INVALID";
        var latest = await repository.LoadAcceptedMatchEventsAsync(matchId, ct);
        return latest.Select(e => e.SemanticFingerprint).SequenceEqual(events.Select(e => e.SemanticFingerprint))
            ? null : ErrorCodes.TeamProfileSourceChanged;
    }

    private static Task<int> FinishAsync(AppDbContext db, Guid matchId, DateTime leaseUntil, string status, CancellationToken ct) =>
        db.MatchProfileProcessingJobs.Where(item => item.MatchId == matchId && item.Status == "PROCESSING" &&
            item.LeaseExpiresAtUtc == leaseUntil)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, status)
                .SetProperty(item => item.LeaseExpiresAtUtc, (DateTime?)null)
                .SetProperty(item => item.LastError, string.Empty), ct);

    // This policy was originally shipped in appsettings.Development.json. Retain its
    // exact scoring inputs for profiles that already accumulated samples under it.
    private static readonly IPlayerAIProfilePolicy LegacyDevelopmentPlayerPolicy =
        new ConfiguredPlayerAIProfilePolicy(Microsoft.Extensions.Options.Options.Create(
            new EchoProtocol.Api.Configurations.PlayerAIProfileSettings
            {
                AlphaConfigVersion = "DEV_PROFILE_ALPHA_V1",
                NormalizationConfigVersion = "DEV_NOISE_NORM_0_200_V1",
                ProfileNoiseFilterVersion = "DEV_NOISE_SPRINT_ONLY_V1",
                SurvivalAlpha = .5m,
                NoiseAlpha = .5m,
                ObjectiveAlpha = .3m,
                ToolUsageAlpha = .3m,
                ToolUsageCountMax = 5,
                ProfileNoiseCountMin = 0,
                ProfileNoiseCountMax = 200,
                NoisePenaltyTypes = ["SPRINT"]
            }));

    private async Task RetryAsync(AppDbContext db, Guid matchId, DateTime leaseUntil, int attempts, string error,
        CancellationToken ct, DateTime? retryUntil = null)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var invalid = error is "TEAM_PROFILE_INVALID" or "TERMINAL_TELEMETRY_CONFLICT" or "PROFILE_ROSTER_CONFLICT";
        var dead = (retryUntil is DateTime limit ? now >= limit : attempts >= 20)
            || error is ErrorCodes.AIProfileLineageVersionConflict
            or ErrorCodes.AIProfileImmutableScoreConflict;
        await db.MatchProfileProcessingJobs.Where(item => item.MatchId == matchId && item.Status == "PROCESSING" &&
            item.LeaseExpiresAtUtc == leaseUntil)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Status, invalid ? "INVALID" : dead ? "FAILED" : "PENDING")
                .SetProperty(item => item.NextAttemptAtUtc, now.AddSeconds(Math.Min(300, attempts * 5)))
                .SetProperty(item => item.LeaseExpiresAtUtc, (DateTime?)null)
                .SetProperty(item => item.LastError, error), ct);
    }
}
