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
                    await CompleteAsync(db, job.MatchId, leaseUntil, ct);
                    return;
                }
            }
            if (result is null || match?.Status != MatchAuthorityStatus.Ended)
            {
                await RetryAsync(db, job.MatchId, leaseUntil, job.Attempts + 1,
                    result is null ? "MATCH_RESULT_PENDING" : "MATCH_AUTHORITY_PENDING", ct);
                return;
            }

            var events = await repository.LoadAcceptedMatchEventsAsync(job.MatchId, ct);
            var terminalEvents = events.Count(item => item.EventType == "MATCH_ENDED");
            if (terminalEvents != 1)
            {
                var retention = scope.ServiceProvider.GetService<IOptions<MatchAuthoritySettings>>()?.Value.TelemetryDelegationRetentionHours
                    ?? new MatchAuthoritySettings().TelemetryDelegationRetentionHours;
                var retryUntil = terminalEvents == 0
                    ? match.EndedAtUtc?.AddHours(retention) : null;
                await RetryAsync(db, job.MatchId, leaseUntil, job.Attempts + 1,
                    terminalEvents == 0 ? "TERMINAL_TELEMETRY_MISSING" : "TERMINAL_TELEMETRY_CONFLICT", ct,
                    retryUntil);
                return;
            }

            var users = await db.MatchPlayerBindings.AsNoTracking().Where(item => item.MatchId == job.MatchId)
                .Select(item => item.UserId).Distinct().OrderBy(userId => userId).ToListAsync(ct);
            foreach (var userId in users)
            {
                var lineage = await db.PlayerAIProfiles.AsNoTracking().Where(x => x.UserId == userId)
                    .Select(x => new { x.AlphaConfigVersion }).SingleOrDefaultAsync(ct);
                var policyVersion = await ProfileTuningService.ReadAsync(db, lineage == null
                    ? job.ProfileTuningVersion : lineage.AlphaConfigVersion, ct);
                var policy = policyVersion is not null ? tuning.PlayerPolicy(policyVersion)
                    : lineage?.AlphaConfigVersion == "DEV_PROFILE_ALPHA_V1" ? LegacyDevelopmentPlayerPolicy
                    : scope.ServiceProvider.GetRequiredService<IPlayerAIProfilePolicy>();
                var updater = new PlayerAIProfileUpdater(db, new MatchTelemetryAggregator(db, repository, policy), policy, clock);
                var updated = await updater.ProcessAsync(job.MatchId, userId, ct);
                if (!updated.IsSuccess)
                {
                    await RetryAsync(db, job.MatchId, leaseUntil, job.Attempts + 1, updated.ErrorCode ?? "PLAYER_PROFILE_PENDING", ct);
                    return;
                }
            }
            var teamVersion = await ProfileTuningService.ReadAsync(db, job.ProfileTuningVersion, ct);
            var teamPolicy = teamVersion is null ? scope.ServiceProvider.GetRequiredService<ITeamProfilePolicy>()
                : tuning.TeamPolicy(teamVersion);
            var team = await new TeamProfileService(db, repository, teamPolicy, clock).ProcessAsync(job.MatchId, ct);
            if (!team.IsSuccess || team.Data?.ProcessingStatus == TeamProfileProcessingStatus.Pending)
            {
                await RetryAsync(db, job.MatchId, leaseUntil, job.Attempts + 1, team.ErrorCode ?? "TEAM_PROFILE_PENDING", ct);
                return;
            }
            await CompleteAsync(db, job.MatchId, leaseUntil, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogError(exception, "Profile post-processing failed for match {MatchId}", job.MatchId);
            await RetryAsync(db, job.MatchId, leaseUntil, job.Attempts + 1, exception.GetType().Name, ct);
        }
    }

    private static Task<int> CompleteAsync(AppDbContext db, Guid matchId, DateTime leaseUntil, CancellationToken ct) =>
        db.MatchProfileProcessingJobs.Where(item => item.MatchId == matchId && item.Status == "PROCESSING" &&
            item.LeaseExpiresAtUtc == leaseUntil)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, "COMPLETED")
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
        // shortcut: retry ends after 20 attempts, add an operator replay path before raising this ceiling.
        var now = clock.GetUtcNow().UtcDateTime;
        var dead = (retryUntil is DateTime limit ? now >= limit : attempts >= 20)
            || error is ErrorCodes.AIProfileLineageVersionConflict
            or ErrorCodes.AIProfileImmutableScoreConflict;
        await db.MatchProfileProcessingJobs.Where(item => item.MatchId == matchId && item.Status == "PROCESSING" &&
            item.LeaseExpiresAtUtc == leaseUntil)
            .ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Status, dead ? "FAILED" : "PENDING")
                .SetProperty(item => item.NextAttemptAtUtc, now.AddSeconds(Math.Min(300, attempts * 5)))
                .SetProperty(item => item.LeaseExpiresAtUtc, (DateTime?)null)
                .SetProperty(item => item.LastError, error), ct);
    }
}
