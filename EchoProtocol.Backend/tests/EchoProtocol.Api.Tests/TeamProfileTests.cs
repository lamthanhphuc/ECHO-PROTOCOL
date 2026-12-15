using System.Security.Claims;
using System.Text.Json;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Controllers;
using EchoProtocol.Api.Data;
using EchoProtocol.Api.Data.Telemetry;
using EchoProtocol.Api.DTOs.Admin;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using EchoProtocol.Api.Services.Interfaces;
using EchoProtocol.Api.Services.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class TeamProfileTests
{
    private const string PhaseA = "TEST_OBJECTIVE_A";
    private const string PhaseB = "TEST_OBJECTIVE_B";
    private static readonly DateTime BaseTime = new(2026, 9, 21, 8, 0, 0, DateTimeKind.Utc);

    [Fact, Trait("Category", "M4TeamProfile")]
    public void ValidObjectivePair_UsesOccurrenceTimestampsAndComputesAvailableComponents()
    {
        var matchId = Guid.NewGuid();
        var projection = Project(matchId, StandardEvents(matchId), TestPolicy([PhaseA]));

        Assert.Equal(30m, projection.ObjectiveTimeSeconds);
        Assert.Equal(TeamMetricStatus.Available, projection.ObjectiveTimeStatus);
        Assert.Equal(50m, projection.ObjectiveSpeedScore);
        Assert.Equal(100m, projection.SurvivalScore);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void AcceptedLifecycleAndAedEvents_PreserveCompletenessAndCoreMetrics()
    {
        var matchId = Guid.NewGuid();
        var events = StandardEvents(matchId).Take(4).Append(
            Event(matchId, "TEAM_TOOL_LIFECYCLE", 5, BaseTime.AddSeconds(45), new(), null, "1.2"))
            .Append(Event(matchId, "AED_V02_WORLD_SAMPLE", 6, BaseTime.AddSeconds(50), new(), null, "1.3"))
            .Append(Event(matchId, "AED_V02_CAPTURE_SEAL", 7, BaseTime.AddSeconds(59),
                new() { ["data"] = new BsonDocument("exclusion", "NONE") }, null, "1.3"))
            .Append(MatchEnd(matchId, 8)).ToArray();

        var projection = Project(matchId, events, TestPolicy([PhaseA]));

        Assert.Equal(TelemetryCompleteness.Complete, projection.Completeness);
        Assert.Equal(30m, projection.ObjectiveTimeSeconds);
        Assert.Equal(100m, projection.SurvivalScore);
    }

    [Theory, Trait("Category", "M4TeamProfile")]
    [InlineData("9.9", "AED_V02_WORLD_SAMPLE", null)]
    [InlineData("1.2", "PHASE_COMPLETED", null)]
    [InlineData("1.3", "PHASE_COMPLETED", null)]
    [InlineData("1.3", "AED_V02_WORLD_SAMPLE", null)]
    [InlineData("1.3", "AED_V02_CAPTURE_EXCLUDED", "DEBUG_GOD_MODE")]
    [InlineData("1.3", "AED_V02_CAPTURE_SEAL", "DEBUG_GAMEPLAY")]
    [InlineData("1.3", "AED_V02_CAPTURE_SEAL", null)]
    public void UnsupportedOrExcludedTelemetry_RemainsInvalid(string schema, string type, string? exclusion)
    {
        var matchId = Guid.NewGuid();
        var data = exclusion is null ? new BsonDocument() : new BsonDocument("exclusion", exclusion);
        var events = StandardEvents(matchId).Take(4).Append(
            Event(matchId, type, 5, BaseTime.AddSeconds(50), new() { ["data"] = data }, null, schema))
            .Append(MatchEnd(matchId, 6)).ToArray();

        var projection = Project(matchId, events, TestPolicy([PhaseA]));

        Assert.Equal(TeamProfileProcessingStatus.Invalid, projection.ProcessingStatus);
        Assert.Equal("TELEMETRY_INTEGRITY_INVALID", projection.ProcessingReason);
        Assert.Null(projection.SurvivalScore);
    }

    [Theory, Trait("Category", "M4TeamProfile")]
    [InlineData(6, 50)] // A second document claims the seal's sequence.
    [InlineData(7, 59)] // AED data follows the seal.
    [InlineData(5, 61)] // The sample's sequence is valid; the seal occurs after the terminal.
    public void MixedStreamWithInvalidSealOrdering_RemainsInvalid(long sampleSequence, int sealSeconds)
    {
        var matchId = Guid.NewGuid();
        var events = StandardEvents(matchId).Take(4).Append(
            Event(matchId, "AED_V02_WORLD_SAMPLE", sampleSequence, BaseTime.AddSeconds(45), new(), null, "1.3"))
            .Append(Event(matchId, "AED_V02_CAPTURE_SEAL", 6, BaseTime.AddSeconds(sealSeconds),
                new() { ["data"] = new BsonDocument("exclusion", "NONE") }, null, "1.3"))
            .Append(MatchEnd(matchId, 8)).ToArray();

        var result = Project(matchId, events, TestPolicy([PhaseA]));

        Assert.Equal(TeamProfileProcessingStatus.Invalid, result.ProcessingStatus);
        Assert.Null(result.SurvivalScore);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void MissingRequiredPair_IsUnavailableNotZero()
    {
        var matchId = Guid.NewGuid();
        var events = StandardEvents(matchId)
            .Where(item => item.EventType != "PHASE_COMPLETED")
            .Select(item => item.EventType == "MATCH_ENDED" ? Clone(item, sequence: 4) : item)
            .ToArray();

        var projection = Project(matchId, events, TestPolicy([PhaseA]));

        Assert.Null(projection.ObjectiveTimeSeconds);
        Assert.Equal(TeamMetricStatus.Unavailable, projection.ObjectiveTimeStatus);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void DuplicateTelemetryIdentity_DoesNotDoubleCount()
    {
        var matchId = Guid.NewGuid();
        var events = StandardEvents(matchId).ToList();
        events.Add(events.Single(item => item.EventType == "PHASE_COMPLETED"));

        var projection = Project(matchId, events, TestPolicy([PhaseA]));

        Assert.Equal(30m, projection.ObjectiveTimeSeconds);
        Assert.Equal(TeamMetricStatus.Available, projection.ObjectiveTimeStatus);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void CompletionBeforeStartSequence_IsInvalid()
    {
        var matchId = Guid.NewGuid();
        var events = StandardEvents(matchId)
            .Select(item => item.EventType switch
            {
                "PHASE_STARTED" => Clone(item, sequence: 4),
                "SECURITY_HOLD_INTERRUPTED" => Clone(item, sequence: 3),
                "PHASE_COMPLETED" => Clone(item, sequence: 2),
                _ => item
            }).ToArray();

        var projection = Project(matchId, events, TestPolicy([PhaseA]));

        Assert.Null(projection.ObjectiveTimeSeconds);
        Assert.Equal(TeamMetricStatus.Invalid, projection.ObjectiveTimeStatus);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void NegativeOccurrenceDuration_IsInvalid()
    {
        var matchId = Guid.NewGuid();
        var events = StandardEvents(matchId)
            .Select(item => item.EventType == "PHASE_STARTED"
                ? Clone(item, timestamp: BaseTime.AddSeconds(50))
                : item).ToArray();

        var projection = Project(matchId, events, TestPolicy([PhaseA]));

        Assert.Equal(TeamMetricStatus.Invalid, projection.ObjectiveTimeStatus);
        Assert.Null(projection.ObjectiveTimeSeconds);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void ForbiddenObjectivePhaseOverlap_IsInvalid()
    {
        var matchId = Guid.NewGuid();
        var events = new[]
        {
            MatchStart(matchId, 1),
            Phase(matchId, "PHASE_STARTED", PhaseA, 2, 10),
            Phase(matchId, "PHASE_STARTED", PhaseB, 3, 20),
            Phase(matchId, "PHASE_COMPLETED", PhaseA, 4, 40),
            Phase(matchId, "PHASE_COMPLETED", PhaseB, 5, 50),
            MatchEnd(matchId, 6)
        };

        var projection = Project(matchId, events, TestPolicy([PhaseA, PhaseB]));

        Assert.Equal(TeamMetricStatus.Invalid, projection.ObjectiveTimeStatus);
        Assert.Equal("OBJECTIVE_PHASE_OVERLAP_FORBIDDEN", projection.ProcessingReason);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void InterruptedHold_RemainsInsideWallClockDuration()
    {
        var matchId = Guid.NewGuid();
        var projection = Project(matchId, StandardEvents(matchId), TestPolicy([PhaseA]));

        Assert.Equal(30m, projection.ObjectiveTimeSeconds);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void InvalidMatchTerminal_InvalidatesComponents()
    {
        var matchId = Guid.NewGuid();
        var facts = new TeamMatchFacts(matchId, MatchOutcome.WIN, 2, true);

        var projection = TeamProfileProjector.Project(
            facts, StandardEvents(matchId), new HashSet<Guid>(), TestPolicy([PhaseA]));

        Assert.Equal(TeamProfileProcessingStatus.Invalid, projection.ProcessingStatus);
        Assert.Null(projection.SurvivalScore);
        Assert.Null(projection.ObjectiveTimeSeconds);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void MissingProductionRegistry_DoesNotInferObjectivePhase()
    {
        var matchId = Guid.NewGuid();
        var policy = new ConfiguredTeamProfilePolicy(Options.Create(new TeamProfileSettings()));

        var projection = Project(matchId, StandardEvents(matchId), policy);

        Assert.Equal(TeamMetricStatus.Invalid, projection.ObjectiveTimeStatus);
        Assert.Null(projection.ObjectiveTimeSeconds);
        Assert.Equal("PHASE_REGISTRY_NOT_CONFIGURED", projection.ProcessingReason);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public void TeamPerformance_RemainsIncompleteWithoutRenormalization()
    {
        var matchId = Guid.NewGuid();
        var projection = Project(matchId, StandardEvents(matchId), TestPolicy([PhaseA]));

        Assert.Equal(TeamPerformanceStatus.Incomplete, projection.TeamPerformanceStatus);
        Assert.Null(projection.TeamPerformanceScore);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public async Task DuplicateProcessing_IsNoOp()
    {
        await using var fixture = await TeamFixture.CreateAsync();
        var service = fixture.Service(TestPolicy([PhaseA]));

        var first = await service.ProcessAsync(fixture.MatchId);
        var duplicate = await service.ProcessAsync(fixture.MatchId);

        Assert.True(first.IsSuccess);
        Assert.True(duplicate.IsSuccess);
        Assert.True(duplicate.Data!.IsDuplicate);
        Assert.Equal(1, (await fixture.Db.TeamProfiles.SingleAsync()).ProcessingRevision);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public async Task CompletedJobRequeue_ReplacesInvalidProjectionFromSameAcceptedSourceAndPinOnce()
    {
        await using var fixture = await TeamFixture.CreateAsync();
        var db = fixture.Db;
        var matchId = fixture.MatchId;
        const string pin = "AI_PROFILE_ADMIN_original";
        var settlement = await db.MatchResults.Include(row => row.Players).SingleAsync();
        settlement.Outcome = MatchOutcome.LOSE;
        settlement.RewardStatus = MatchRewardStatus.Completed;
        settlement.Players.Single().Survived = false;
        var wallet = new Wallet { Id = Guid.NewGuid(), UserId = fixture.UserId, Balance = 30, UpdatedAt = BaseTime };
        db.Wallets.Add(wallet);
        db.MatchRewardGrants.Add(new MatchRewardGrant
        {
            Id = Guid.NewGuid(), MatchId = matchId, UserId = fixture.UserId, WalletId = wallet.Id,
            CurrencyAmount = 30, ExperiencePointsAwarded = 12, ProcessedAtUtc = BaseTime
        });
        db.PlayerProfiles.Add(new PlayerProfile
        {
            Id = Guid.NewGuid(), UserId = fixture.UserId, DisplayName = "Test player",
            ExperiencePoints = 12, LifetimeExperiencePoints = 12, CreatedAt = BaseTime, UpdatedAt = BaseTime
        });
        var settings = new ProfileTuning(.5m, .5m, .3m, .3m, 0, 200, 5, ["SPRINT"], 120, 900, 3, 8, 30, 14);
        foreach (var version in new[] { pin, "AI_PROFILE_ADMIN_newer" })
            db.ProfileTuningVersions.Add(new ProfileTuningVersion
            {
                Version = version, Revision = version == pin ? 1 : 2, PublishedByUserId = fixture.UserId,
                PublishedAtUtc = BaseTime, SettingsJson = JsonSerializer.Serialize(settings)
            });
        db.MatchProfileProcessingJobs.Add(new MatchProfileProcessingJob
            { MatchId = matchId, ProfileTuningVersion = pin, NextAttemptAtUtc = BaseTime });
        await db.SaveChangesAsync();
        fixture.Repository.Set(
        [
            MatchStart(matchId, 1),
            Event(matchId, "TEAM_TOOL_LIFECYCLE", 2, BaseTime.AddSeconds(20), new(), null, "1.2"),
            Event(matchId, "AED_V02_WORLD_SAMPLE", 3, BaseTime.AddSeconds(30), new(), null, "1.3"),
            Event(matchId, "AED_V02_CAPTURE_SEAL", 4, BaseTime.AddSeconds(59),
                new() { ["data"] = new BsonDocument("exclusion", "NONE") }, null, "1.3"),
            Event(matchId, "MATCH_ENDED", 5, BaseTime.AddSeconds(60),
                new() { ["data"] = new BsonDocument { ["outcome"] = "FAILURE", ["survivorCount"] = 0 } },
                "TEAM_ELIMINATED")
        ]);
        var playerSettings = Options.Create(new PlayerAIProfileSettings());
        var teamSettings = Options.Create(new TeamProfileSettings());
        var tuning = new ProfileTuningService(db, playerSettings, teamSettings, TimeProvider.System);
        await using var services = new ServiceCollection()
            .AddScoped(_ => new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(db.Database.GetDbConnection()).Options))
            .AddSingleton<ITelemetryEventRepository>(fixture.Repository)
            .AddScoped(sp => new ProfileTuningService(sp.GetRequiredService<AppDbContext>(),
                playerSettings, teamSettings, TimeProvider.System))
            .BuildServiceProvider();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        async Task ProcessQueuedJob()
        {
            using var worker = new MatchProfilePostProcessingWorker(services.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System, NullLogger<MatchProfilePostProcessingWorker>.Instance);
            await worker.StartAsync(timeout.Token);
            try
            {
                while ((await db.MatchProfileProcessingJobs.AsNoTracking().SingleAsync(timeout.Token)).Status != "COMPLETED")
                    await Task.Delay(25, timeout.Token);
            }
            finally { await worker.StopAsync(CancellationToken.None); }
        }

        await ProcessQueuedJob();
        var prior = await db.TeamProfiles.SingleAsync();
        var source = prior.SourceFingerprint;
        var expectedProjection = prior.ProjectionFingerprint;
        // Reproduce the stored pre-fix projection while retaining the same accepted events and original pin.
        prior.ProcessingStatus = TeamProfileProcessingStatus.Invalid;
        prior.ProcessingReason = "TELEMETRY_INTEGRITY_INVALID";
        prior.TelemetryCompleteness = TelemetryCompleteness.Invalid.ToString();
        prior.SurvivalScore = null;
        prior.SurvivalStatus = TeamMetricStatus.Invalid;
        prior.ProjectionFingerprint = new string('A', 64);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var player = await db.PlayerAIProfiles.AsNoTracking().Select(row => new { row.ProfileRevision, row.NoiseScore }).SingleAsync();
        var contributions = await db.MatchScores.AsNoTracking().OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.SemanticFingerprint, row.ContributionStatus }).ToArrayAsync();
        Assert.NotEmpty(contributions);

        var controller = new AdminController(null!, NullLogger<AdminController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, fixture.UserId.ToString()), new Claim(ClaimTypes.Role, "ADMIN")], "test"))
            } }
        };
        var events = await fixture.Repository.LoadAcceptedMatchEventsAsync(matchId, timeout.Token);
        foreach (var incomplete in new[]
        {
            events.Where(e => e.EventType != "MATCH_ENDED"),
            events.Where(e => e.EventType != "MATCH_STARTED"),
            events.Append(events.Single(e => e.EventType == "MATCH_ENDED"))
        })
        {
            fixture.Repository.Set(incomplete);
            var rejected = await controller.ReprocessProfiles(matchId, tuning, fixture.Repository, timeout.Token);
            Assert.Equal(409, Assert.IsAssignableFrom<ObjectResult>(rejected).StatusCode);
            Assert.Equal("COMPLETED", (await db.MatchProfileProcessingJobs.AsNoTracking().SingleAsync()).Status);
        }
        fixture.Repository.Set(events);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.IsType<OkObjectResult>(await controller.ReprocessProfiles(matchId, tuning, fixture.Repository, timeout.Token));
            var queued = await db.MatchProfileProcessingJobs.AsNoTracking().SingleAsync();
            Assert.Equal("PENDING", queued.Status);
            Assert.Equal(pin, queued.ProfileTuningVersion);
            await ProcessQueuedJob();
            var corrected = await db.TeamProfiles.AsNoTracking().SingleAsync();
            Assert.Equal(2, corrected.ProcessingRevision);
            Assert.Equal(source, corrected.SourceFingerprint);
            Assert.Equal(expectedProjection, corrected.ProjectionFingerprint);
            Assert.Equal(pin, corrected.NormalizationConfigVersion);
            Assert.Equal(TeamProfileProcessingStatus.Processed, corrected.ProcessingStatus);
            Assert.Equal(0m, corrected.SurvivalScore);
            Assert.Equal(TeamMetricStatus.Available, corrected.SurvivalStatus);
            Assert.Equal(TeamMetricStatus.Invalid, corrected.ObjectiveTimeStatus);
            Assert.Null(corrected.ObjectiveTimeSeconds);
            Assert.Null(corrected.TeamPerformanceScore);
        }
        Assert.Equal(player, await db.PlayerAIProfiles.AsNoTracking().Select(row => new { row.ProfileRevision, row.NoiseScore }).SingleAsync());
        Assert.Equal(contributions, await db.MatchScores.AsNoTracking().OrderBy(row => row.Id)
            .Select(row => new { row.Id, row.SemanticFingerprint, row.ContributionStatus }).ToArrayAsync());
        Assert.Equal(30, (await db.Wallets.AsNoTracking().SingleAsync()).Balance);
        Assert.Equal(12, (await db.PlayerProfiles.AsNoTracking().SingleAsync()).ExperiencePoints);
        Assert.Equal(12, (await db.MatchRewardGrants.AsNoTracking().SingleAsync()).ExperiencePointsAwarded);
        var unchanged = await db.MatchResults.AsNoTracking().SingleAsync();
        Assert.Equal(MatchOutcome.LOSE, unchanged.Outcome);
        Assert.Equal(MatchRewardStatus.Completed, unchanged.RewardStatus);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public async Task ChangedInvalidEvidence_ReplacesOldAvailableProjection()
    {
        await using var fixture = await TeamFixture.CreateAsync();
        var service = fixture.Service(TestPolicy([PhaseA]));
        Assert.True((await service.ProcessAsync(fixture.MatchId)).IsSuccess);
        fixture.Repository.Set(StandardEvents(fixture.MatchId)
            .Select(item => item.EventType == "PHASE_STARTED"
                ? Clone(item, timestamp: BaseTime.AddSeconds(50)) : item));

        var changed = await service.ProcessAsync(fixture.MatchId);
        var stored = await fixture.Db.TeamProfiles.SingleAsync();

        Assert.True(changed.IsSuccess);
        Assert.Equal(2, stored.ProcessingRevision);
        Assert.Equal(TeamMetricStatus.Invalid, stored.ObjectiveTimeStatus);
        Assert.Null(stored.ObjectiveTimeSeconds);
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public async Task ProfilesAreMatchScopedAndDeferredFieldsRemainNull()
    {
        await using var fixture = await TeamFixture.CreateAsync();
        var secondMatch = await fixture.AddMatchAsync();
        fixture.Repository.Set(StandardEvents(fixture.MatchId).Concat(StandardEvents(secondMatch)));
        var service = fixture.Service(TestPolicy([PhaseA]));

        Assert.True((await service.ProcessAsync(fixture.MatchId)).IsSuccess);
        Assert.True((await service.ProcessAsync(secondMatch)).IsSuccess);
        var profiles = await fixture.Db.TeamProfiles.OrderBy(item => item.MatchId).ToArrayAsync();

        Assert.Equal(2, profiles.Length);
        Assert.All(profiles, profile =>
        {
            Assert.Null(profile.SplitTime);
            Assert.Null(profile.AvgDistance);
            Assert.Null(profile.ReviveSuccess);
            Assert.Null(profile.ResourceEfficiency);
            Assert.Null(profile.Communication);
            Assert.Null(profile.WipeRecovery);
            Assert.Equal(TeamMetricStatus.Deferred, profile.TeamworkStatus);
            Assert.Null(profile.TeamPerformanceScore);
            Assert.Equal(TeamPerformanceStatus.Incomplete, profile.TeamPerformanceStatus);
        });
    }

    [Fact, Trait("Category", "M4TeamProfile")]
    public async Task LegacyObjectivePreviewRequiresTheSameSourceAndPreservesStoredRevision()
    {
        await using var fixture = await TeamFixture.CreateAsync();
        var db = fixture.Db;
        var id = fixture.MatchId;
        var binding = await db.MatchAuthorityBindings.SingleAsync();
        binding.MapId = "SciFi";
        binding.Difficulty = "NORMAL";
        (await db.MatchResults.SingleAsync()).RewardStatus = MatchRewardStatus.Completed;
        db.MatchProfileProcessingJobs.Add(new MatchProfileProcessingJob
            { MatchId = id, Status = "COMPLETED", NextAttemptAtUtc = BaseTime });
        await db.SaveChangesAsync();
        fixture.Repository.Set(ExpeditionEvents(id, "SciFi", 5));
        var legacy = fixture.Service(new ConfiguredTeamProfilePolicy(Options.Create(new TeamProfileSettings())));
        Assert.True((await legacy.ProcessAsync(id)).IsSuccess);
        var tuning = new ProfileTuningService(db, Options.Create(new PlayerAIProfileSettings()),
            Options.Create(ReleaseSettings()), TimeProvider.System);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var audit = new AdaptiveMatchAuditService(db, fixture.Repository,
            NullLogger<AdaptiveMatchAuditService>.Instance, cache, tuning);
        async Task<JsonElement> Preview() => JsonSerializer.SerializeToElement((await audit.GetAsync(id, default)).Data)
            .GetProperty("teamProfile").GetProperty("ObjectivePreview");

        Assert.Equal(25m, (await Preview()).GetProperty("Seconds").GetDecimal());
        fixture.Repository.Set(ExpeditionEvents(id, "SciFi", 4));
        Assert.Equal(JsonValueKind.Null, (await Preview()).ValueKind);
        var saved = await db.TeamProfiles.AsNoTracking().SingleAsync();
        Assert.Equal("PHASE_REGISTRY_NOT_CONFIGURED", saved.ProcessingReason);
        Assert.Null(saved.ObjectiveTimeSeconds);
        Assert.Equal(1, saved.ProcessingRevision);
    }

    private static TeamProfileSettings ReleaseSettings() => new ConfigurationBuilder()
        .AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json")).Build()
        .GetSection(TeamProfileSettings.SectionName).Get<TeamProfileSettings>()!;

    private static List<TelemetryEventDocument> ExpeditionEvents(Guid id, string scene, int count)
    {
        string[] phases = ["CORE_COLLECTION", "ZONE_2_OBJECTIVE", "ZONE_3_FIND_FRIGATE", "ZONE_3_PUSH_FRIGATE", "FINAL_HUNT"];
        var start = MatchStart(id, 1);
        start.ValueJson["data"]["mapId"] = scene;
        var events = new List<TelemetryEventDocument> { start };
        for (int i = 0; i < count; i++)
        {
            events.Add(Phase(id, "PHASE_STARTED", phases[i], events.Count + 1, i * 10 + 1));
            events.Add(Phase(id, "PHASE_COMPLETED", phases[i], events.Count + 1, i * 10 + 6));
        }
        events.Add(Phase(id, "PHASE_STARTED", "ESCAPE", events.Count + 1, 50));
        events.Add(MatchEnd(id, events.Count + 1));
        return events;
    }

    [Theory, Trait("Category", "M4TeamProfile")]
    [InlineData("SciFi", "M2-MAP-1", 5, 25)]
    [InlineData("Scene_A", "EXPEDITION-SCENE-A", 4, 20)]
    public async Task PublishedTuningCountsOnlyPairedObjectivesForTheMap(string map, string scene, int count, int seconds)
    {
        await using var fixture = await TeamFixture.CreateAsync();
        var tuning = new ProfileTuningService(fixture.Db, Options.Create(new PlayerAIProfileSettings()),
            Options.Create(ReleaseSettings()), TimeProvider.System);
        var policy = tuning.TeamPolicy(new ProfileTuningVersion
        {
            Version = "pinned",
            SettingsJson = JsonSerializer.Serialize(new ProfileTuning(.5m, .5m, .3m, .3m, 0, 200, 5, ["SPRINT"], 0, 100, 3, 8, 30, 14))
        });
        var id = fixture.MatchId;
        var result = TeamProfileProjector.Project(new TeamMatchFacts(id, MatchOutcome.WIN, 1, true, map),
            ExpeditionEvents(id, scene, count), new HashSet<Guid>(), policy);
        Assert.Equal("EXPEDITION_PHASES_V1", policy.PhaseRegistryVersion);
        Assert.Equal(TeamMetricStatus.Available, result.ObjectiveTimeStatus);
        Assert.Equal((decimal)seconds, result.ObjectiveTimeSeconds);
        Assert.Equal(100m - seconds, result.ObjectiveSpeedScore);
    }

    [Theory, Trait("Category", "M4TeamProfile")]
    [InlineData("SciFi", "SciFi", 4, "OBJECTIVE_PHASE_PAIR_MISSING")]
    [InlineData("PURGE-SCENE-B", "Scene_B", 0, "OBJECTIVE_PHASES_UNSUPPORTED")]
    [InlineData("Scene_A", "SciFi", 5, "OBJECTIVE_MAP_MISMATCH")]
    [InlineData("SciFi", "SciFi", 5, "OBJECTIVE_PHASE_SEQUENCE_INVALID")]
    public void UnsupportedOrInconsistentPhasesNeverEstimateTime(string map, string scene, int count, string reason)
    {
        var id = Guid.NewGuid();
        var events = ExpeditionEvents(id, scene, count);
        if (reason == "OBJECTIVE_PHASE_SEQUENCE_INVALID")
        {
            foreach (int i in new[] { 1, 2 })
                (events[i].ValueJson["context"]["phase"], events[i + 2].ValueJson["context"]["phase"]) =
                    (events[i + 2].ValueJson["context"]["phase"], events[i].ValueJson["context"]["phase"]);
        }
        var result = TeamProfileProjector.Project(new TeamMatchFacts(id, MatchOutcome.WIN, 1, true, map),
            events, new HashSet<Guid>(), new ConfiguredTeamProfilePolicy(Options.Create(ReleaseSettings())));
        Assert.Equal(reason, result.ProcessingReason);
        Assert.Null(result.ObjectiveTimeSeconds);
        Assert.Null(result.ObjectiveSpeedScore);
    }

    private static TeamProfileProjection Project(
        Guid matchId,
        IReadOnlyCollection<TelemetryEventDocument> events,
        ITeamProfilePolicy policy) =>
        TeamProfileProjector.Project(
            new TeamMatchFacts(matchId, MatchOutcome.WIN, 1, true),
            events, new HashSet<Guid>(), policy);

    private static ITeamProfilePolicy TestPolicy(string[] phases, string[]? overlaps = null) =>
        new ConfiguredTeamProfilePolicy(Options.Create(new TeamProfileSettings
        {
            TeamPerformanceFormulaVersion = "TEST_TEAM_PERFORMANCE_FOUR_COMPONENT_V0",
            PhaseRegistryVersion = "TEST_PHASE_REGISTRY_V1",
            NormalizationConfigVersion = "TEST_OBJECTIVE_NORMALIZATION_V1",
            ObjectiveBearingPhases = phases,
            AllowedOverlapPairs = overlaps ?? [],
            ObjectiveTimeMin = 0,
            ObjectiveTimeMax = 60,
            ObjectiveWeight = 0.25m,
            SurvivalWeight = 0.25m,
            TeamworkWeight = 0.25m,
            ResourceWeight = 0.25m
        }));

    private static TelemetryEventDocument[] StandardEvents(Guid matchId) =>
    [
        MatchStart(matchId, 1),
        Phase(matchId, "PHASE_STARTED", PhaseA, 2, 10),
        Phase(matchId, "SECURITY_HOLD_INTERRUPTED", PhaseA, 3, 20),
        Phase(matchId, "PHASE_COMPLETED", PhaseA, 4, 40),
        MatchEnd(matchId, 5)
    ];

    private static TelemetryEventDocument MatchStart(Guid matchId, long sequence) =>
        Event(matchId, "MATCH_STARTED", sequence, BaseTime,
            new BsonDocument
            {
                ["context"] = new BsonDocument { ["teamSize"] = 1, ["researchCaptureEnabled"] = false },
                ["data"] = new BsonDocument { ["mapId"] = "test" }
            }, "MATCH_READY");

    private static TelemetryEventDocument MatchEnd(Guid matchId, long sequence) =>
        Event(matchId, "MATCH_ENDED", sequence, BaseTime.AddSeconds(60),
            new BsonDocument
            {
                ["context"] = new BsonDocument { ["phase"] = "MATCH_END" },
                ["data"] = new BsonDocument { ["outcome"] = "SUCCESS", ["durationSeconds"] = 60, ["survivorCount"] = 1 }
            }, "TEAM_ESCAPED");

    private static TelemetryEventDocument Phase(
        Guid matchId, string type, string phase, long sequence, int seconds) =>
        Event(matchId, type, sequence, BaseTime.AddSeconds(seconds),
            new BsonDocument
            {
                ["context"] = new BsonDocument { ["phase"] = phase },
                ["data"] = new BsonDocument()
            }, type == "PHASE_COMPLETED" ? "OBJECTIVE_COMPLETED" : null);

    private static TelemetryEventDocument Event(
        Guid matchId, string type, long sequence, DateTime timestamp,
        BsonDocument value, string? reason, string schema = "1.1") => new()
    {
        Id = Guid.NewGuid(), MatchId = matchId, EventType = type, EventSequence = sequence,
        Ts = timestamp, ValueJson = value, ReasonCode = reason, SchemaVersion = schema,
        SemanticFingerprint = new string((char)('0' + (int)(sequence % 10)), 64), IngestedAt = BaseTime
    };

    private static TelemetryEventDocument Clone(
        TelemetryEventDocument source, long? sequence = null, DateTime? timestamp = null) => new()
    {
        Id = source.Id, MatchId = source.MatchId, UserId = source.UserId,
        EventType = source.EventType, EventSequence = sequence ?? source.EventSequence,
        Ts = timestamp ?? source.Ts, ValueJson = source.ValueJson, ReasonCode = source.ReasonCode,
        SchemaVersion = source.SchemaVersion, SemanticFingerprint = source.SemanticFingerprint,
        IngestedAt = source.IngestedAt
    };

    private sealed class MutableTelemetryRepository : ITelemetryEventRepository
    {
        private TelemetryEventDocument[] _events = [];
        public MutableTelemetryRepository(IEnumerable<TelemetryEventDocument> events) => Set(events);
        public void Set(IEnumerable<TelemetryEventDocument> events) => _events = events.ToArray();
        public Task<IReadOnlyList<TelemetryEventDocument>> LoadAcceptedMatchEventsAsync(Guid matchId, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TelemetryEventDocument>>(_events.Where(item => item.MatchId == matchId).ToArray());
        public Task EnsureIndexesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<TelemetryWriteResult> AtomicCommitBatchAsync(IReadOnlyCollection<TelemetryEventDocument> events, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TelemetryWriteResult> InsertBatchAsync(IReadOnlyCollection<TelemetryEventDocument> events, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TelemetryWriteItemResult>> LoadConflictsAsync(IReadOnlyCollection<TelemetryEventDocument> events, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TelemetryMatchBoundary>> LoadMatchBoundariesAsync(IReadOnlyCollection<Guid> matchIds, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class TeamFixture : IAsyncDisposable
    {
        private readonly SqliteConnection _connection;
        public AppDbContext Db { get; }
        public MutableTelemetryRepository Repository { get; }
        public Guid UserId { get; }
        public Guid MatchId { get; }

        private TeamFixture(SqliteConnection connection, AppDbContext db,
            MutableTelemetryRepository repository, Guid userId, Guid matchId)
        {
            _connection = connection; Db = db; Repository = repository;
            UserId = userId; MatchId = matchId;
        }

        public static async Task<TeamFixture> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(connection).Options);
            await db.Database.EnsureCreatedAsync();
            var userId = Guid.NewGuid();
            var matchId = Guid.NewGuid();
            db.Users.Add(new User
            {
                Id = userId, Email = $"{userId:N}@test.local", Username = $"u{userId:N}",
                PasswordHash = "hash", Role = UserRole.PLAYER, Status = UserStatus.ACTIVE,
                CreatedAt = BaseTime, UpdatedAt = BaseTime
            });
            AddMatch(db, matchId, userId);
            await db.SaveChangesAsync();
            return new TeamFixture(connection, db,
                new MutableTelemetryRepository(StandardEvents(matchId)), userId, matchId);
        }

        public async Task<Guid> AddMatchAsync()
        {
            var matchId = Guid.NewGuid();
            AddMatch(Db, matchId, UserId);
            await Db.SaveChangesAsync();
            return matchId;
        }

        public TeamProfileService Service(ITeamProfilePolicy policy) =>
            new(Db, Repository, policy, TimeProvider.System);

        private static void AddMatch(AppDbContext db, Guid matchId, Guid userId)
        {
            db.MatchAuthorityBindings.Add(new MatchAuthorityBinding
            {
                MatchId = matchId, FusionSessionName = $"team-{matchId:N}", HostUserId = userId,
                MaxPlayers = 4, Status = MatchAuthorityStatus.Ended,
                LeaseExpiresAtUtc = BaseTime, CreatedAtUtc = BaseTime.AddMinutes(-2),
                UpdatedAtUtc = BaseTime, StartedAtUtc = BaseTime.AddMinutes(-2), EndedAtUtc = BaseTime,
                Players = [new MatchPlayerBinding
                {
                    Id = Guid.NewGuid(), MatchId = matchId, UserId = userId,
                    FusionActorNumber = 1, JoinProofId = Guid.NewGuid(),
                    BoundAtUtc = BaseTime.AddMinutes(-2), LastSeenAtUtc = BaseTime
                }]
            });
            db.MatchResults.Add(new MatchResult
            {
                MatchId = matchId, SubmittedByUserId = userId, Outcome = MatchOutcome.WIN,
                StartedAtUtc = BaseTime.AddMinutes(-2), EndedAtUtc = BaseTime,
                DurationSeconds = 120, ObjectiveCompletion = 1, PlayerCount = 1,
                PayloadHash = new string('A', 64), RewardStatus = MatchRewardStatus.Pending,
                SubmittedAtUtc = BaseTime,
                Players = [new MatchResultPlayer { MatchId = matchId, UserId = userId, Survived = true }]
            });
        }

        public async ValueTask DisposeAsync()
        {
            await Db.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
