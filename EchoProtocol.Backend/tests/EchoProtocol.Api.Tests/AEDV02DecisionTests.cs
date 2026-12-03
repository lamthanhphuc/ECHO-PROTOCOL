using System.Text.Json;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.Api.Common;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data.Telemetry;
using EchoProtocol.Api.DTOs.Scenarios;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class ScenarioServiceTests
{
    [Theory, Trait("Category", "AEDV02")]
    [InlineData("40001", true)]
    [InlineData("40P01", true)]
    [InlineData("23505", true)]
    [InlineData("23503", false)]
    public void V02_LedgerHandlesWrappedPostgresConflicts(string sqlState, bool expected)
    {
        var postgres = new Npgsql.PostgresException("write failure", "ERROR", "ERROR", sqlState);
        var failure = new InvalidOperationException("provider wrapped the failure",
            new DbUpdateException("save failed", postgres));
        var classify = typeof(AEDV02DecisionService).GetMethod("IsLedgerWriteConflict",
            System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(expected, (bool)classify.Invoke(null, [failure])!);
    }

    [Fact, Trait("Category", "AEDV02")]
    public void V02_ConsumedToolRemainsAvailableForResourceLineageOnly()
    {
        var match = Guid.NewGuid();
        var user = Guid.NewGuid();
        TelemetryEventDocument Tool(int sequence, string action, int charges)
        {
            var data = new BsonDocument
            {
                ["action"] = action, ["instanceId"] = "noise:1", ["toolId"] = 2,
                ["zone"] = 1, ["remainingCharges"] = charges
            };
            if (action != "SPAWN") data["ownerUserId"] = user.ToString("D");
            return V02Event(match, "TEAM_TOOL_LIFECYCLE", sequence, Now, "1.2", new BsonDocument
            {
                ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = sequence,
                    ["occurrenceKey"] = "noise:" + sequence },
                ["data"] = data
            });
        }
        TelemetryEventDocument[] events =
        [
            V02Event(match, "PHASE_STARTED", 1, Now, "1.1",
                new BsonDocument { ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION" } }),
            Tool(2, "SPAWN", 1), Tool(3, "PICKUP", 1), Tool(4, "CONSUME", 0)
        ];
        var ledger = typeof(AEDV02DecisionService).Assembly.GetType(
            "EchoProtocol.Api.Services.AEDPhase8LifecycleReconcilerV1", throwOnError: true)!;
        var reconstruct = ledger.GetMethod("TryReconstruct")!;
        object?[] args = [events, match, 4L, new HashSet<Guid> { user }, false, null, null, null, false];
        Assert.True((bool)reconstruct.Invoke(null, args)!);
        Assert.Empty((System.Collections.IDictionary)args[5]!);

        args[8] = true;
        Assert.True((bool)reconstruct.Invoke(null, args)!);
        var consumed = ((System.Collections.IDictionary)args[5]!)["noise:1"]!;
        Assert.Equal("Consumed", consumed.GetType().GetProperty("Location")!.GetValue(consumed));
        Assert.Equal(user, consumed.GetType().GetProperty("Owner")!.GetValue(consumed));
    }

    private static async Task<Fixture> ValidV02Fixture()
    {
        var fixture = await ValidAEDv2Fixture();
        // Normal-envelope scenarios explicitly issue zero extras; support carry-over has its own integration case.
        foreach (var candidate in fixture.Db.ScenarioConfigs.Where(x => !x.IsFixedFallback)) candidate.IsActive = false;
        await fixture.Db.SaveChangesAsync();
        return fixture;
    }
    [Theory, Trait("Category", "AEDV02")]
    [InlineData("valid")]
    [InlineData("missing-player")]
    [InlineData("missing-tool")]
    [InlineData("forged-charges")]
    [InlineData("forged-minion")]
    [InlineData("missing-consumer")]
    [InlineData("wrong-consumer-value")]
    public async Task V02_ReceiptWorldMustIndependentlyReconcileRosterToolsAndMinionPopulation(string mutation)
    {
        await using var f = await ValidV02Fixture();
        var scenario = (await f.Service.ResolvePreMatchAsync(f.HostId, f.MatchId, AdaptiveRequest())).Data!;
        var (world, request) = await V02WorldEvidence(f, planRevision: 1);
        var events = world.ToList(); var repository = new MutableV02Repository(events);
        var service = new AEDV02DecisionService(f.Db, new AEDV02SourceVerifier(f.Db, repository, new FixedClock(Now)), repository,
            new FixedClock(Now), Options.Create(new AEDV02PilotSettings { Enabled = true }));
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.Lobby; await f.Db.SaveChangesAsync();
        var approval = (await service.SubmitAsync(f.HostId, f.MatchId, V02Request(f, scenario, request.SceneManifestFingerprint,
            AEDV02Plan.Normal(), 0, null, 0))).Data!;
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.InMatch; await f.Db.SaveChangesAsync();
        var effect = V02Effect(f, events, approval, "AEDPolicyEnvelope", AEDV02Key.CabinetAmbushEnabled, 2400, events.Count + 1, Now);
        events.Add(effect); V02AppendWindow(f, events, AEDV02Plan.Normal(), 1, 2401, Now, 1);
        var sample = JsonSerializer.Deserialize<AEDV02WorldSample>(events.Last().ValueJson["data"]["world"].ToJson())!;
        switch (mutation)
        {
            case "missing-player": sample.Players = sample.Players.Take(1).ToArray(); break;
            case "missing-tool": sample.Tools = sample.Tools.Skip(1).ToArray(); break;
            case "forged-charges": sample.Tools.Single(x => x.ToolId == 2).RemainingCharges = 2; break;
            case "forged-minion": sample.Minions = [new AEDV02ThreatSource { NetworkId = "unspawned:minion", State = "IDLE", Zone = 1 }]; break;
            case "missing-consumer": sample.Stalkers[0].ConsumerValues = []; break;
            case "wrong-consumer-value": sample.Stalkers[0].ConsumerValues[0] = 1.5; break;
        }
        events.Last().ValueJson["data"]["world"] = BsonDocument.Parse(JsonSerializer.Serialize(sample));
        var accepted = await TelemetryServiceTests.IngestV02Trace(f.MatchId, events, Now, V02TelemetryAuthority(f), f.HostId);
        events.Clear(); events.AddRange(accepted);
        var receipt = new AEDV02ReceiptRequest(Guid.NewGuid(), effect.Id, 1, approval.PlanFingerprint, 2400);
        var result = await service.ConfirmAsync(f.HostId, f.MatchId, approval.DecisionId, receipt);
        if (mutation == "valid")
        { Assert.True(result.IsSuccess, result.Message); Assert.True((await service.ConfirmAsync(f.HostId, f.MatchId, approval.DecisionId, receipt)).Data!.IsReplay); }
        else { Assert.False(result.IsSuccess); Assert.Equal(mutation is "missing-consumer" or "wrong-consumer-value"
            ? "HOLD_STALKER_CONSUMER_NOT_OBSERVED" : "HOLD_WORLD_EFFECT_NOT_OBSERVED", result.Message); }
    }
    [Theory, Trait("Category", "AEDV02")]
    [InlineData("valid", null)]
    [InlineData("missing-terminal", "HOLD_MATCH_TERMINAL_PROOF_MISSING")]
    [InlineData("effect-after-terminal", "HOLD_EFFECT_AFTER_MATCH_END")]
    [InlineData("wrong-host", "AED_V02_HOST_REQUIRED")]
    public async Task V02_LateReceiptRequiresPreTerminalWorldProof(string mode, string? rejection)
    {
        await using var f = await ValidV02Fixture();
        var scenario = (await f.Service.ResolvePreMatchAsync(f.HostId, f.MatchId, AdaptiveRequest())).Data!;
        var (world, request) = await V02WorldEvidence(f, planRevision: 1);
        var events = world.ToList(); var repository = new MutableV02Repository(events);
        var service = new AEDV02DecisionService(f.Db, new AEDV02SourceVerifier(f.Db, repository, new FixedClock(Now)), repository,
            new FixedClock(Now), Options.Create(new AEDV02PilotSettings { Enabled = true }));
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.Lobby; await f.Db.SaveChangesAsync();
        var initial = (await service.SubmitAsync(f.HostId, f.MatchId, V02Request(f, scenario, request.SceneManifestFingerprint, AEDV02Plan.Normal(), 0, null, 0))).Data!;
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.InMatch; await f.Db.SaveChangesAsync();
        var effect = V02Effect(f, events, initial, "AEDPolicyEnvelope", AEDV02Key.CabinetAmbushEnabled, 2400, events.Count + 1, Now); events.Add(effect);
        V02AppendWindow(f, events, AEDV02Plan.Normal(), 1, 2401, Now, 1);
        if (mode != "missing-terminal") events.Add(V02Event(f.MatchId, "MATCH_ENDED", events.Count + 1, Now.AddSeconds(1), "1.1", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "MATCH_END", ["authorityTick"] = 2460 },
            ["data"] = new BsonDocument { ["outcome"] = "SUCCESS", ["durationSeconds"] = 61, ["survivorCount"] = 2 } }));
        var accepted = await TelemetryServiceTests.IngestV02Trace(f.MatchId, events, Now.AddSeconds(1), V02TelemetryAuthority(f), f.HostId);
        events.Clear(); events.AddRange(accepted);
        if (mode == "effect-after-terminal")
        {
            events.RemoveAll(x => x.Id == effect.Id);
            effect = V02Effect(f, events, initial, "AEDPolicyEnvelope", AEDV02Key.CabinetAmbushEnabled, 2461, events.Last().EventSequence + 1, Now.AddSeconds(2));
            events.Add(effect);
        }
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.Ended;
        f.Db.MatchAuthorityBindings.Single().LeaseExpiresAtUtc = Now; await f.Db.SaveChangesAsync();
        var receipt = new AEDV02ReceiptRequest(Guid.NewGuid(), effect.Id, 1, initial.PlanFingerprint, 2400);
        var result = await service.ConfirmAsync(mode == "wrong-host" ? Guid.NewGuid() : f.HostId, f.MatchId, initial.DecisionId, receipt);
        if (rejection != null) { Assert.False(result.IsSuccess); Assert.Equal(rejection, result.Message); return; }
        Assert.True(result.IsSuccess, result.Message); Assert.Equal("APPLIED", result.Data!.ApplyStatus);
        Assert.True((await service.ConfirmAsync(f.HostId, f.MatchId, initial.DecisionId, receipt)).Data!.IsReplay);
    }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData(false, "HOLD_INSUFFICIENT_EVIDENCE")]
    [InlineData(true, "HOLD_HISTORICAL_OPPORTUNITIES_REQUIRED")]
    public async Task V02_VerifiedPressureAndClaimedSkillRows_CannotCertifyUnsupportedHistoricalCompetence(bool pilot, string reason)
    {
        await using var f = await ValidV02Fixture();
        var scenario = (await f.Service.ResolvePreMatchAsync(f.HostId, f.MatchId, AdaptiveRequest())).Data!;
        var (world, sourceRequest) = await V02WorldEvidence(f, planRevision: 1, pilot: pilot);
        var events = world.ToList(); var repository = new MutableV02Repository(events);
        var verifier = new AEDV02SourceVerifier(f.Db, repository, new FixedClock(Now));
        var service = new AEDV02DecisionService(f.Db, verifier, repository, new FixedClock(Now), Options.Create(new AEDV02PilotSettings { Enabled = true }));
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.Lobby; await f.Db.SaveChangesAsync();
        var initialRequest = V02Request(f, scenario, sourceRequest.SceneManifestFingerprint, AEDV02Plan.Normal(), 0, null, 0);
        var initial = (await service.SubmitAsync(f.HostId, f.MatchId, initialRequest)).Data!;
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.InMatch; await f.Db.SaveChangesAsync();
        var effect = V02Effect(f, events, initial, "AEDPolicyEnvelope", AEDV02Key.CabinetAmbushEnabled, 2400, events.Count + 1, Now);
        events.Add(effect);
        var source = await verifier.VerifyAsync(f.MatchId, sourceRequest);
        Assert.True(source.IsSuccess, source.Message);
        var users = source.Data!.PlayerPressure.Keys.ToArray();
        Assert.Equal(pilot, source.Data.PressureComplete);
        var context = source.Data.SceneManifestFingerprint + "|Normal|" + AEDV02Plan.CatalogVersion;
        for (int i = 0; i < 3; i++)
        {
            var prior = Guid.NewGuid();
            f.Db.MatchAuthorityBindings.Add(new MatchAuthorityBinding { MatchId = prior, HostUserId = f.HostId,
                FusionSessionName = "hist-" + prior.ToString("N"), MaxPlayers = 4, Status = MatchAuthorityStatus.InMatch, LeaseExpiresAtUtc = Now.AddMinutes(1), CreatedAtUtc = Now, UpdatedAtUtc = Now });
            foreach (var user in users) f.Db.MatchPlayerBindings.Add(new MatchPlayerBinding { Id = Guid.NewGuid(), MatchId = prior, UserId = user,
                JoinProofId = Guid.NewGuid(), FusionActorNumber = Array.IndexOf(users, user) + 1, BoundAtUtc = Now, LastSeenAtUtc = Now });
            await f.Db.SaveChangesAsync();
            var priorRoster = AEDV02Plan.Hash(prior.ToString("D") + "|" + string.Join(',', users.Order().Select(x => x.ToString("D"))));
            var priorEvents = world.Select(item =>
            {
                var json = item.ValueJson.DeepClone().AsBsonDocument;
                if (item.EventType == "AED_V02_WORLD_SAMPLE")
                { json["data"]["world"]["RosterIdentity"] = priorRoster; json["data"]["world"]["PlanRevision"] = 0; }
                return V02Event(prior, item.EventType, item.EventSequence, item.Ts, item.SchemaVersion, json, item.UserId);
            }).ToArray();
            var reconstructed = await new AEDV02SourceVerifier(f.Db, new AcceptedEvidenceRepository(priorEvents), new FixedClock(Now)).VerifyAsync(prior, sourceRequest);
            Assert.True(reconstructed.IsSuccess, reconstructed.Message);
            foreach (var user in users) foreach (var dimension in Enum.GetValues<AEDSkillDimensionV1>())
                f.Db.AEDV02SkillObservations.Add(new AEDV02SkillObservation { Id = Guid.NewGuid(), MatchId = prior, UserId = user,
                    Dimension = dimension.ToString(), ComparisonContextKey = context, SourceFingerprint = reconstructed.Data!.Fingerprint,
                    Eligible = 8, ResolvedSuccess = 8, VerifiedAtUtc = Now });
        }
        await f.Db.SaveChangesAsync();
        var observed = JsonSerializer.Deserialize<AEDV02WorldSample>(world.Last().ValueJson["data"]["world"].ToJson())!;
        observed.Tick = 2401;
        events.Add(V02Event(f.MatchId, "AED_V02_WORLD_SAMPLE", events.Count + 1, Now, "1.3", BsonDocument.Parse(JsonSerializer.Serialize(new
            { context = new { phase = "CORE_COLLECTION", authorityTick = 2401, occurrenceKey = "world:2401" }, data = new { world = observed } }))));
        Assert.True((await service.ConfirmAsync(f.HostId, f.MatchId, initial.DecisionId, new AEDV02ReceiptRequest(Guid.NewGuid(), effect.Id, 1, initial.PlanFingerprint, 2400))).IsSuccess);
        var increase = await service.SubmitAsync(f.HostId, f.MatchId, V02Request(f, scenario, sourceRequest.SceneManifestFingerprint,
            AEDV02Plan.Normal().With(AEDV02Key.ChaseSpeed, 8), 1, source.Data, 1));
        Assert.True(increase.IsSuccess, increase.Message);
        Assert.Equal("HOLD", increase.Data!.ApprovalStatus);
        Assert.Equal(reason, increase.Data.ReasonCode);
        Assert.Equal("NOT_APPLICABLE", increase.Data.ApplyStatus);
    }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData("stalker-relief", "APPROVED")]
    [InlineData("missing-minion-evidence", "HOLD")]
    [InlineData("resource-grade", "HOLD")]
    [InlineData("adverse", "HOLD")]
    public async Task V02_UnknownResourceAccessOnlyBlocksActionsThatRequireIt(string action, string status)
    {
        await using var f = await ValidV02Fixture();
        var scenario = (await f.Service.ResolvePreMatchAsync(f.HostId, f.MatchId, AdaptiveRequest())).Data!;
        var (world, sourceRequest) = await V02WorldEvidence(f, geometry: true, planRevision: 1);
        var events = V02PressureTrace(f, world, pilot: true).ToList();
        var downedUser = f.Db.MatchPlayerBindings.First(x => x.MatchId == f.MatchId).UserId;
        foreach (var item in events.Where(x => x.EventType == "AED_V02_WORLD_SAMPLE" &&
            x.Ts >= Now.AddSeconds(-10) && x.Ts < Now.AddSeconds(-5)))
        {
            var sample = JsonSerializer.Deserialize<AEDV02WorldSample>(item.ValueJson["data"]["world"].ToJson())!;
            sample.Players.Single(x => x.UserId == downedUser).X = 50;
            sample.Players.Single(x => x.UserId == downedUser).Z = 50;
            item.ValueJson["data"]["world"] = BsonDocument.Parse(JsonSerializer.Serialize(sample));
        }
        events = (await TelemetryServiceTests.IngestV02Trace(f.MatchId, events, Now, V02TelemetryAuthority(f), f.HostId)).ToList();
        var repository = new MutableV02Repository(events);
        var clock = new MutableV02Clock(Now);
        var verifier = new AEDV02SourceVerifier(f.Db, repository, clock);
        var service = new AEDV02DecisionService(f.Db, verifier, repository, clock, Options.Create(new AEDV02PilotSettings { Enabled = true }));
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.Lobby;
        await f.Db.SaveChangesAsync();
        var initial = await service.SubmitAsync(f.HostId, f.MatchId,
            V02Request(f, scenario, sourceRequest.SceneManifestFingerprint, AEDV02Plan.Normal(), 0, null, 0));
        Assert.True(initial.IsSuccess, initial.Message);
        Assert.Equal("APPROVED", initial.Data!.ApprovalStatus);

        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.InMatch;
        await f.Db.SaveChangesAsync();
        var effect = V02Effect(f, events, initial.Data, "AEDPolicyEnvelope", AEDV02Key.CabinetAmbushEnabled, 2400, events.Count + 1, Now);
        events.Add(effect);
        V02AppendWindow(f, events, AEDV02Plan.Normal(), 1, 2401, Now, 1);
        var receipt = new AEDV02ReceiptRequest(Guid.NewGuid(), effect.Id, 1, initial.Data.PlanFingerprint, 2400);
        Assert.True((await service.ConfirmAsync(f.HostId, f.MatchId, initial.Data.DecisionId, receipt)).IsSuccess);

        var source = await verifier.VerifyAsync(f.MatchId, sourceRequest);
        Assert.True(source.IsSuccess, source.Message);
        Assert.False(source.Data!.PressureComplete);
        Assert.Equal(new[] { "ResourceAccess" }, source.Data.MissingChannels);
        Assert.True(source.Data.PressureComponents[downedUser][0] > 0);
        var plan = action switch
        {
            "stalker-relief" => AEDV02Plan.Normal().With(AEDV02Key.ChaseSpeed, 7),
            "missing-minion-evidence" => AEDV02Plan.Normal().With(AEDV02Key.Zone1MinionCap, 0),
            "resource-grade" => AEDV02Plan.Normal().With(AEDV02Key.ResourceGrade, 1),
            _ => AEDV02Plan.Normal().With(AEDV02Key.ChaseSpeed, 8)
        };
        var decision = await service.SubmitAsync(f.HostId, f.MatchId,
            V02Request(f, scenario, sourceRequest.SceneManifestFingerprint, plan, 1, source.Data, 1));

        Assert.True(decision.IsSuccess, decision.Message);
        Assert.Equal(status, decision.Data!.ApprovalStatus);
        if (action == "missing-minion-evidence") Assert.Equal("HOLD_RELIEF_CAUSE_UNVERIFIED", decision.Data.ReasonCode);
        if (action is "resource-grade" or "adverse") Assert.Contains("HOLD", decision.Data.ReasonCode);
    }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData(true, "HOLD", 10)]
    [InlineData(false, "APPROVED", 10)]
    [InlineData(true, "HOLD", 180)]
    [InlineData(false, "APPROVED", 180)]
    [InlineData(true, "HOLD", 180, "FAILED_EFFECT")]
    [InlineData(true, "APPROVED", 180, "ABORTED")]
    public async Task V02_ReliefCooldownCannotReuseSevereEpisode(bool sameEpisode, string expected, int elapsed, string applyStatus = "APPLIED")
    {
        await using var f = await ValidV02Fixture();
        var scenario = (await f.Service.ResolvePreMatchAsync(f.HostId, f.MatchId, AdaptiveRequest())).Data!;
        var (world, sourceRequest) = await V02WorldEvidence(f, geometry: true, planRevision: 1);
        var events = V02PressureTrace(f, world, pilot: true).ToList();
        var onsetSampleEvent = events.First(x => x.EventType == "AED_V02_WORLD_SAMPLE");
        var onsetSample = JsonSerializer.Deserialize<AEDV02WorldSample>(onsetSampleEvent.ValueJson["data"]["world"].ToJson())!;
        onsetSample.Stalkers[0].State = "SEARCH";
        onsetSample.Stalkers[0].TargetUserId = null;
        onsetSampleEvent.ValueJson["data"]["world"] = BsonDocument.Parse(JsonSerializer.Serialize(onsetSample));
        var repository = new MutableV02Repository(events);
        var clock = new MutableV02Clock(Now);
        var verifier = new AEDV02SourceVerifier(f.Db, repository, clock);
        var service = new AEDV02DecisionService(f.Db, verifier, repository, clock,
            Options.Create(new AEDV02PilotSettings { Enabled = true }));

        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.Lobby;
        await f.Db.SaveChangesAsync();
        var initial = await service.SubmitAsync(f.HostId, f.MatchId,
            V02Request(f, scenario, sourceRequest.SceneManifestFingerprint, AEDV02Plan.Normal(), 0, null, 0));
        Assert.Equal("APPROVED", initial.Data!.ApprovalStatus);
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.InMatch;
        await f.Db.SaveChangesAsync();
        var effect = V02Effect(f, events, initial.Data, "AEDPolicyEnvelope", AEDV02Key.CabinetAmbushEnabled,
            2400, events.Count + 1, Now);
        events.Add(effect);
        V02AppendWindow(f, events, AEDV02Plan.Normal(), 1, 2401, Now, 1);
        Assert.True((await service.ConfirmAsync(f.HostId, f.MatchId, initial.Data.DecisionId,
            new AEDV02ReceiptRequest(Guid.NewGuid(), effect.Id, 1, initial.Data.PlanFingerprint, 2400))).IsSuccess);

        var source = await verifier.VerifyAsync(f.MatchId, sourceRequest);
        Assert.True(source.IsSuccess, source.Message);
        var severe = Assert.Single(source.Data!.ResolvedOpportunities!, x => x.Axis == "Stalker" && x.Resolution == "Failure" && !AEDV02PilotPolicy.IsDownRelief(x));
        string priorFingerprint = AEDV02Plan.Hash("prior-source");
        var priorOpportunities = source.Data.ResolvedOpportunities!.Select(x => new AEDV02ResolvedOpportunity
        {
            Id = sameEpisode ? x.Id : x.Id + ":prior", UserId = x.UserId, Axis = x.Axis, ToolId = x.ToolId,
            Resolution = x.Resolution, StartTick = x.StartTick, EndTick = x.EndTick
        }).ToArray();
        f.Db.AEDV02VerifiedSources.Add(new EchoProtocol.Api.Entities.AEDV02VerifiedSource
        {
            Fingerprint = priorFingerprint, MatchId = f.MatchId, PhaseOrdinal = source.Data.PhaseOrdinal,
            StartTick = source.Data.StartTick, EndTick = source.Data.EndTick, EndEventSequence = 1,
            RosterIdentity = source.Data.RosterIdentity, SceneManifestFingerprint = source.Data.SceneManifestFingerprint,
            ReconstructedJson = JsonSerializer.Serialize(source.Data with { ResolvedOpportunities = priorOpportunities }),
            VerifiedAtUtc = Now.AddSeconds(-10), SourceEndedAtUtc = source.Data.SourceEndedAtUtc
        });
        var applied = f.Db.AEDV02Decisions.Single(x => x.DecisionId == initial.Data.DecisionId);
        if (applyStatus == "ABORTED")
        {
            // An aborted proposal is a separate ledger row; the applied revision remains the lineage anchor.
            applied = (EchoProtocol.Api.Entities.AEDV02Decision)f.Db.Entry(applied).CurrentValues.ToObject();
            applied.DecisionId = Guid.NewGuid(); applied.PlanRevision = 2; applied.ExpectedPlanRevision = 1;
            applied.PhaseOrdinal = source.Data.PhaseOrdinal; applied.DecisionPoint = "SAFE_WINDOW"; applied.WindowSequence = 1;
            applied.WindowId = AEDV02Plan.WindowId(f.MatchId, source.Data.PhaseOrdinal, AEDV02DecisionPoint.SAFE_WINDOW,
                1, source.Data.StartTick, source.Data.EndTick, priorFingerprint);
            applied.RequestFingerprint = AEDV02Plan.Hash("aborted-proposal");
            applied.CreatedAtUtc = Now; applied.ExpiresAtUtc = Now.AddSeconds(10);
            var abortedPlan = AEDV02Plan.Normal().With(AEDV02Key.DetectionAcquireSeconds, 1.5);
            applied.PlanValuesJson = JsonSerializer.Serialize(abortedPlan.ToArray()); applied.PlanFingerprint = abortedPlan.Fingerprint();
            applied.PreviousPlanFingerprint = initial.Data.PlanFingerprint;
            applied.ReceiptId = null; applied.EffectEventId = null; applied.AppliedTick = null;
            f.Db.AEDV02Decisions.Add(applied);
        }
        applied.ChangedKey = AEDV02Key.DetectionAcquireSeconds.ToString();
        applied.SourceFingerprint = priorFingerprint;
        applied.ApplyStatus = applyStatus;
        applied.AppliedAtUtc = applyStatus == "ABORTED" ? null : Now.AddSeconds(-elapsed);
        await f.Db.SaveChangesAsync();

        string immutableJson = f.Db.AEDV02VerifiedSources.Single(x => x.Fingerprint == source.Data.Fingerprint).ReconstructedJson;
        var refreshed = await verifier.VerifyAsync(f.MatchId, sourceRequest);
        Assert.True(refreshed.IsSuccess, refreshed.Message);
        Assert.Equal(immutableJson, f.Db.AEDV02VerifiedSources.Single(x => x.Fingerprint == source.Data.Fingerprint).ReconstructedJson);
        Assert.True(source.Data.SafeWindow);
        if (applyStatus == "ABORTED")
        {
            Assert.True(AEDV02PilotPolicy.ReliefEvidenceAvailable(refreshed.Data!.ResolvedOpportunities, AEDV02Key.ChaseSpeed,
                refreshed.Data.PlayerPressure.First(x => x.Value > 0).Key));
            Assert.Contains(refreshed.Data.ResolvedOpportunities!, x => AEDV02PilotPolicy.IsDownRelief(x) && x.Resolution == "Failure");
        }
        var plan = AEDV02Plan.Normal().With(AEDV02Key.ChaseSpeed, 7);
        var request = V02Request(f, scenario, sourceRequest.SceneManifestFingerprint, plan, 1, source.Data, applyStatus == "ABORTED" ? 2 : 1);
        var decision = await service.SubmitAsync(f.HostId, f.MatchId, request);
        Assert.True(decision.IsSuccess, decision.Message);
        Assert.Equal(immutableJson, f.Db.AEDV02VerifiedSources.Single(x => x.Fingerprint == source.Data.Fingerprint).ReconstructedJson);
        Assert.Equal(expected, decision.Data!.ApprovalStatus);
        if (sameEpisode && applyStatus != "ABORTED") Assert.Equal("HOLD_RELIEF_CAUSE_UNVERIFIED", decision.Data.ReasonCode);
        else Assert.Equal("APPROVED_REV02_PILOT", decision.Data.ReasonCode);
    }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData("fixed", "AED_V02_REQUEST_INVALID")]
    [InlineData("difficulty", "AED_V02_REQUEST_INVALID")]
    [InlineData("disabled", "HOLD_GAMEPLAY_DISABLED")]
    [InlineData("client", "AED_V02_HOST_REQUIRED")]
    [InlineData("lease", "AED_V02_LEASE_EXPIRED")]
    [InlineData("revision", "ABORT_STALE_REVISION")]
    [InlineData("fingerprint", "ABORT_STALE_REVISION")]
    [InlineData("roster", "HOLD_STALE_SNAPSHOT")]
    [InlineData("snapshot", "HOLD_STALE_SNAPSHOT")]
    [InlineData("window", "AED_V02_WINDOW_ID_INVALID")]
    [InlineData("cross-match", "AED_V02_HOST_REQUIRED")]
    [InlineData("scene", "HOLD_UNTRUSTED_SCENE_MANIFEST")]
    [InlineData("phase", "HOLD_DECISION_WINDOW_CLOSED")]
    [InlineData("disconnect", "HOLD_ROSTER_NOT_CURRENT")]
    [InlineData("unsupported-history", "HOLD_HISTORICAL_OPPORTUNITIES_REQUIRED")]
    [InlineData("unsupported-placement", "HOLD_RESOURCE_PLACEMENT_SOURCE_REQUIRED")]
    public async Task V02_RealApproval_FailsClosedBeforeAnyPendingApply(string failure, string reason)
    {
        await using var f = await ValidV02Fixture();
        var scenario = (await f.Service.ResolvePreMatchAsync(f.HostId, f.MatchId, AdaptiveRequest())).Data!;
        var (events, source) = await V02WorldEvidence(f, planRevision: 1);
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.Lobby;
        var request = V02Request(f, scenario, source.SceneManifestFingerprint, AEDV02Plan.Normal(), 0, null, 0);
        switch (failure)
        {
            case "fixed": request = request with { ResolutionMode = "Fixed" }; break;
            case "difficulty": request = request with { Difficulty = "Hard" }; break;
            case "lease": f.Db.MatchAuthorityBindings.Single().LeaseExpiresAtUtc = Now; break;
            case "revision": request = request with { ExpectedPlanRevision = 1 }; break;
            case "fingerprint": request = request with { PreviousPlanFingerprint = AEDV02Plan.Hash("wrong") }; break;
            case "roster": request = request with { RosterIdentity = AEDV02Plan.Hash("wrong") }; break;
            case "snapshot": request = request with { SnapshotFingerprint = AEDV02Plan.Hash("wrong") }; break;
            case "window": request = request with { WindowId = AEDV02Plan.Hash("wrong") }; break;
            case "scene": request = request with { SceneManifestFingerprint = AEDV02Plan.Hash("wrong") }; break;
            case "phase": f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.InMatch; break;
            case "disconnect": f.Db.MatchPlayerBindings.First().DisconnectedAtUtc = Now; break;
            case "unsupported-history": request = request with { PlanValues = AEDV02Plan.Normal().With(AEDV02Key.ChaseSpeed, 8).ToArray() }; break;
            case "unsupported-placement": request = request with { PlanValues = AEDV02Plan.Normal().With(AEDV02Key.ResourceGrade, 1).ToArray() }; break;
        }
        await f.Db.SaveChangesAsync();
        var repository = new AcceptedEvidenceRepository(events);
        var verifier = new AEDV02SourceVerifier(f.Db, repository, new FixedClock(Now));
        var service = new AEDV02DecisionService(f.Db, verifier, repository, new FixedClock(Now),
            Options.Create(new AEDV02PilotSettings { Enabled = failure != "disabled" }));
        var result = await service.SubmitAsync(failure == "client" ? Guid.NewGuid() : f.HostId,
            failure == "cross-match" ? Guid.NewGuid() : f.MatchId, request);
        Assert.Equal(reason, result.IsSuccess ? result.Data!.ReasonCode : result.Message);
        Assert.DoesNotContain(f.Db.AEDV02Decisions, x => x.ApplyStatus is "PENDING" or "APPLIED");
    }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 5)]
    public async Task V02_RealApproval_PreMatchTwoSamePhaseWindowsAndObservedReceipts(bool pilot, int hostClockBehind)
    {
        await using var f = await ValidV02Fixture();
        var scenario = (await f.Service.ResolvePreMatchAsync(f.HostId, f.MatchId, AdaptiveRequest())).Data!;
        var (world, sourceRequest) = await V02WorldEvidence(f, geometry: true, planRevision: 1);
        var events = (await TelemetryServiceTests.IngestV02Trace(f.MatchId, V02PressureTrace(f, world, pilot, verifiedDown: true), Now, V02TelemetryAuthority(f), f.HostId)).ToList();
        var storage = new MutableV02Repository(events);
        var clock = new MutableV02Clock(Now);
        var verifier = new AEDV02SourceVerifier(f.Db, storage, clock);
        var service = new AEDV02DecisionService(f.Db, verifier, storage, clock, Options.Create(new AEDV02PilotSettings { Enabled = true }));
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.Lobby;
        await f.Db.SaveChangesAsync();
        var initialRequest = V02Request(f, scenario, sourceRequest.SceneManifestFingerprint, AEDV02Plan.Normal(), 0, null, 0);
        var initial = await service.SubmitAsync(f.HostId, f.MatchId, initialRequest);
        Assert.True(initial.IsSuccess, initial.Message);
        Assert.Equal("APPROVED", initial.Data!.ApprovalStatus);
        Assert.Equal(1, initial.Data.PlanRevision);
        Assert.True((await service.SubmitAsync(f.HostId, f.MatchId, initialRequest)).Data!.IsReplay);
        f.Db.MatchAuthorityBindings.Single().Status = MatchAuthorityStatus.InMatch;
        await f.Db.SaveChangesAsync();
        var envelope = V02Effect(f, events, initial.Data, "AEDPolicyEnvelope", AEDV02Key.CabinetAmbushEnabled, 2400, events.Count + 1, Now);
        events.Add(envelope);
        var initialReceipt = new AEDV02ReceiptRequest(Guid.NewGuid(), envelope.Id, 1, initial.Data.PlanFingerprint, 2400);
        Assert.Equal("HOLD_WORLD_EFFECT_NOT_OBSERVED", (await service.ConfirmAsync(f.HostId, f.MatchId, initial.Data.DecisionId, initialReceipt)).Message);
        V02AppendWindow(f, events, AEDV02Plan.Normal(), 1, 2401, Now, 1);
        Assert.True((await service.ConfirmAsync(f.HostId, f.MatchId, initial.Data.DecisionId, initialReceipt)).IsSuccess);

        var source = await verifier.VerifyAsync(f.MatchId, sourceRequest);
        Assert.True(source.IsSuccess, source.Message);
        Assert.Equal(pilot, source.Data!.PressureComplete);
        if (pilot)
        {
            Assert.Contains(source.Data.ResolvedOpportunities!, x => x.Axis == "Teamwork" && x.Resolution == "Success");
            Assert.Contains(source.Data.ResolvedOpportunities!, x => x.Axis == "Tool" && x.ToolId == 3 && x.Resolution == "Success");
        }
        Assert.NotEmpty(source.Data!.RecentDownUsers);
        Assert.Contains(source.Data.ResolvedOpportunities!, x => AEDV02PilotPolicy.IsDownRelief(x) && x.Resolution == "Failure");
        var plan2 = AEDV02Plan.Normal().With(AEDV02Key.ChaseSpeed, 7);
        var request2 = V02Request(f, scenario, sourceRequest.SceneManifestFingerprint, plan2, 1, source.Data, 1);
        var approval2 = await service.SubmitAsync(f.HostId, f.MatchId, request2);
        Assert.True(approval2.IsSuccess, approval2.Message);
        Assert.True(approval2.Data!.ApprovalStatus == "APPROVED", approval2.Data.ReasonCode);
        Assert.Equal(2, approval2.Data.PlanRevision);
        var effect2 = V02Effect(f, events, approval2.Data, "StalkerFusionRuntime", AEDV02Key.ChaseSpeed, 2401, events.Count + 1,
            Now.AddSeconds(-hostClockBehind));
        events.Add(effect2);
        var receipt2 = new AEDV02ReceiptRequest(Guid.NewGuid(), effect2.Id, 2, plan2.Fingerprint(), 2401);
        Assert.Equal("AED_V02_HOST_REQUIRED", (await service.ConfirmAsync(Guid.NewGuid(), f.MatchId, request2.DecisionId, receipt2)).Message);
        Assert.Equal("AED_V02_RECEIPT_CONFLICT", (await service.ConfirmAsync(f.HostId, f.MatchId, request2.DecisionId,
            receipt2 with { PlanRevision = 1 })).Message);
        Assert.Equal("AED_V02_RECEIPT_CONFLICT", (await service.ConfirmAsync(f.HostId, f.MatchId, request2.DecisionId,
            receipt2 with { PlanFingerprint = AEDV02Plan.Normal().Fingerprint() })).Message);
        Assert.Equal("HOLD_EFFECT_NOT_ACCEPTED", (await service.ConfirmAsync(f.HostId, f.MatchId, request2.DecisionId,
            receipt2 with { EffectEventId = Guid.NewGuid() })).Message);
        effect2.ValueJson["data"]["effect"]["ObservedValue"] = 999d;
        Assert.Equal("AED_V02_EFFECT_MISMATCH", (await service.ConfirmAsync(f.HostId, f.MatchId, request2.DecisionId, receipt2)).Message);
        effect2.ValueJson["data"]["effect"]["ObservedValue"] = plan2.Get(AEDV02Key.ChaseSpeed);
        Assert.Equal("HOLD_WORLD_EFFECT_NOT_OBSERVED", (await service.ConfirmAsync(f.HostId, f.MatchId, request2.DecisionId, receipt2)).Message);
        V02AppendWindow(f, events, plan2, 2, 2401, Now, 1);
        Assert.True((await service.ConfirmAsync(f.HostId, f.MatchId, request2.DecisionId, receipt2)).IsSuccess);
        var persisted = await f.Db.AEDV02Decisions.AsNoTracking()
            .SingleAsync(item => item.DecisionId == request2.DecisionId);
        Assert.Equal(f.MatchId, persisted.MatchId);
        Assert.Equal(request2.DecisionId, persisted.DecisionId);
        Assert.Equal(2, persisted.PlanRevision);
        Assert.Equal(plan2.Fingerprint(), persisted.PlanFingerprint);
        Assert.Equal("APPROVED", persisted.ApprovalStatus);
        Assert.Equal("APPLIED", persisted.ApplyStatus);
        Assert.Equal(receipt2.ReceiptId, persisted.ReceiptId);
        Assert.Equal(effect2.Id, persisted.EffectEventId);
        Assert.Equal(receipt2.AppliedTick, persisted.AppliedTick);
        Assert.NotNull(persisted.AppliedAtUtc);
        Assert.Equal(AEDV02Key.ChaseSpeed.ToString(), persisted.ChangedKey);
        Assert.Equal(plan2.ToArray(), JsonSerializer.Deserialize<double[]>(persisted.PlanValuesJson));
        Assert.Equal(plan2.Get(AEDV02Key.ChaseSpeed),
            effect2.ValueJson["data"]["effect"]["ObservedValue"].AsDouble);

        var replay = await service.ConfirmAsync(f.HostId, f.MatchId, request2.DecisionId, receipt2);
        Assert.True(replay.Data!.IsReplay);
        Assert.Equal(1, await f.Db.AEDV02Decisions.AsNoTracking()
            .CountAsync(item => item.DecisionId == request2.DecisionId));
        Assert.Equal("AED_V02_RECEIPT_IDENTITY_CONFLICT", (await service.ConfirmAsync(f.HostId, f.MatchId, request2.DecisionId, receipt2 with { ReceiptId = Guid.NewGuid() })).Message);

        clock.UtcNow = Now.AddSeconds(121);
        V02AppendWindow(f, events, plan2, 2, 7860, Now.AddSeconds(91), 31, verifiedDown: true);
        var secondSource = await verifier.VerifyAsync(f.MatchId, sourceRequest with { StartTick = 7860, EndTick = 9660 });
        Assert.True(secondSource.IsSuccess, secondSource.Message);
        var plan3 = plan2.With(AEDV02Key.DetectionAcquireSeconds, 1.5);
        var request3 = V02Request(f, scenario, sourceRequest.SceneManifestFingerprint, plan3, 2, secondSource.Data!, 2);
        var approval3 = await service.SubmitAsync(f.HostId, f.MatchId, request3);
        Assert.True(approval3.IsSuccess, approval3.Message);
        Assert.True(approval3.Data!.ApprovalStatus == "APPROVED", approval3.Data.ReasonCode);
        Assert.Equal(3, approval3.Data.PlanRevision);
        Assert.Equal(2, approval3.Data.WindowSequence);
        Assert.Equal(approval2.Data.PhaseOrdinal, approval3.Data.PhaseOrdinal);
        Assert.Equal("HOLD_PREVIOUS_RECEIPT_PENDING", (await service.SubmitAsync(f.HostId, f.MatchId,
            request3 with { DecisionId = Guid.NewGuid(), WindowSequence = 3 })).Message);
        var effect3 = V02Effect(f, events, approval3.Data, "StalkerFusionRuntime", AEDV02Key.DetectionAcquireSeconds, 9661, events.Count + 1, clock.UtcNow);
        events.Add(effect3);
        V02AppendWindow(f, events, plan3, 3, 9661, clock.UtcNow, 1);
        var receipt3 = new AEDV02ReceiptRequest(Guid.NewGuid(), effect3.Id, 3, plan3.Fingerprint(), 9661);
        Assert.True((await service.ConfirmAsync(f.HostId, f.MatchId, request3.DecisionId, receipt3)).IsSuccess);
        Assert.Equal("ABORT_STALE_SOURCE_REVISION", (await service.SubmitAsync(f.HostId, f.MatchId,
            request3 with { DecisionId = Guid.NewGuid(), ExpectedPlanRevision = 3, PreviousPlanFingerprint = plan3.Fingerprint(), WindowSequence = 3 })).Message);
    }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData("future-relief", true)]
    [InlineData("current-zone", false)]
    [InlineData("downed-recipient", false)]
    [InlineData("wrong-direction", false)]
    public async Task V02_PlacementServiceValidatesUnspawnedTransitionReservation(string mode, bool expected)
    {
        await using var f = await ValidV02Fixture();
        var (accepted, _) = await V02WorldEvidence(f, geometry: true, planRevision: 1);
        var events = accepted.ToList();
        var last = events.Last(x => x.EventType == "AED_V02_WORLD_SAMPLE");
        var world = JsonSerializer.Deserialize<AEDV02WorldSample>(last.ValueJson["data"]["world"].ToJson())!;
        var user = world.Players[0].UserId;
        var oldId = AEDV02Plan.Hash("future-old");
        var newId = AEDV02Plan.Hash("future-new");
        var manifest = new AEDV02SceneManifest { SceneVersion = "transition-test", MinimumToolSpacing = 0, Markers = [
            new AEDV02SceneMarker { Id = "Z2_ENTRY", Zone = 2, Kind = "ENTRY", X = 4, Z = 1 },
            new AEDV02SceneMarker { Id = oldId, Zone = 2, Kind = "TOOL", AllowedToolIds = [3], ResourceRole = "SideRoom", X = 6, Z = 1 },
            new AEDV02SceneMarker { Id = newId, Zone = 2, Kind = "TOOL", AllowedToolIds = [3],
                ResourceRole = mode == "wrong-direction" ? "SideRoom" : "MainRoute", X = 5, Z = 1 },
            new AEDV02SceneMarker { Id = AEDV02Plan.Hash("safe"), Zone = 2, Kind = "SAFE_ROOM",
                X = 71, Z = 71, InteractionBounds = [70, -1, 70, 72, 3, 72] }
        ], NavCells = [new AEDV02NavCell { Id = 0, A = [0, 0, 0], B = [10, 0, 0], C = [0, 0, 10] }] };
        world.Players[0].X = 5; world.Players[0].Z = 2;
        world.Supply = new AEDV02SupplySource { SpawnedZones = [1], Reservations = [
            new AEDV02SupplyReservation { Zone = 2, ToolId = 3, MarkerId = oldId } ] };
        Assert.True(world.IsValid());
        last.ValueJson["data"]["world"] = BsonDocument.Parse(JsonSerializer.Serialize(world));
        var repository = new MutableV02Repository(events);
        var service = new AEDV02DecisionService(f.Db, new AEDV02SourceVerifier(f.Db, repository, new FixedClock(Now)), repository,
            new FixedClock(Now), Options.Create(new AEDV02PilotSettings { Enabled = true }));
        var source = new AEDV02SourceResult(AEDV02Plan.Hash("transition-source"), world.PhaseOrdinal, 600, world.Tick,
            world.RosterIdentity, world.SceneManifestFingerprint, new() { [user] = .5 }, new() { [user] = [0, 0, 0, 0, .5] },
            new() { [user] = "resource:1" }, [], true, world.LogicalPhase, world.Zone, world.PhaseName,
            world.PlanRevision, world.PlanFingerprint, Now, true, [], ResourceNeeds: [new AEDV02ResourceNeed {
                UserId = user, CauseEventId = Guid.NewGuid(), ToolId = 3, Downed = mode == "downed-recipient" }]);
        var method = typeof(AEDV02DecisionService).GetMethod("ValidatePlacement", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var proposed = new[] { new AEDV02ProposedReservation { Zone = 2, ToolId = 3, MarkerId = newId } };
        if (mode == "future-relief")
        {
            Assert.True(manifest.TryIsInsideSafeRoom(5, 0, 1, out var inside));
            Assert.False(inside);
            Assert.True(manifest.TryPathIntersectsSafeRoom([[4, 0, 1], [5, 0, 1]], out var intersects));
            Assert.False(intersects);
            Assert.True(manifest.HasReachableGeometry([4, 0, 1], [5, 0, 1], world.Doors));
            Assert.True(AEDV02ResourcePlacement.ValidateProposed(manifest, world, proposed, 1));
            Assert.True(AEDV02ResourcePlacement.HasMaterialPlacementEffect(manifest, world, source.ResourceNeeds!, proposed, 2));
        }
        var result = await (Task<bool>)method.Invoke(service, [f.MatchId, proposed, source, 1,
            mode == "current-zone" ? 1 : 2, false, JsonSerializer.Serialize(manifest), CancellationToken.None, false])!;
        Assert.Equal(expected, result);
    }

    private static AEDV02DecisionRequest V02Request(Fixture f, ScenarioDecisionResponse scenario, string manifest, AEDV02Plan plan,
        int revision, AEDV02SourceResult? source, int sequence)
    {
        var point = source == null ? AEDV02DecisionPoint.PRE_MATCH : AEDV02DecisionPoint.SAFE_WINDOW;
        return new AEDV02DecisionRequest(Guid.NewGuid(), source?.PhaseOrdinal ?? 0, point.ToString(), sequence,
            AEDV02Plan.WindowId(f.MatchId, source?.PhaseOrdinal ?? 0, point, sequence, source?.StartTick ?? 0, source?.EndTick ?? 0, source?.Fingerprint ?? string.Empty),
            revision, source?.PlanFingerprint ?? AEDV02Plan.Normal().Fingerprint(), plan.ToArray(), scenario.SnapshotId,
            scenario.SnapshotContentFingerprint, scenario.RosterIdentity, source?.Fingerprint ?? string.Empty,
            source?.StartTick ?? 0, source?.EndTick ?? 0, manifest, AEDV02PilotPolicy.Version, AEDV02Plan.CatalogVersion, "Adaptive", "Normal", source?.PhaseName ?? "CORE_COLLECTION");
    }
    private static TelemetryEventDocument[] V02PressureTrace(Fixture f, TelemetryEventDocument[] events, bool pilot = false, bool verifiedDown = false)
    {
        var user = f.Db.MatchPlayerBindings.First(x => x.MatchId == f.MatchId).UserId;
        var reviver = f.Db.MatchPlayerBindings.First(x => x.MatchId == f.MatchId && x.UserId != user).UserId;
        var trace = events.ToList();
        foreach (var item in trace.Where(x => x.EventType == "AED_V02_WORLD_SAMPLE"))
        {
            var sample = JsonSerializer.Deserialize<AEDV02WorldSample>(item.ValueJson["data"]["world"].ToJson())!;
            if (pilot) sample.OpportunityContractVersion = AEDV02PilotOpportunities.Version;
            sample.Stalkers = new[] { new AEDV02ThreatSource { NetworkId = "stalker:1", Zone = 1,
                State = item.Ts < Now.AddSeconds(-10) ? "CHASE" : "SEARCH", EpisodeId = "chase:1",
                TargetUserId = item.Ts < Now.AddSeconds(-10) ? user : null } };
            sample.Players.Single(x => x.UserId == user).LifeState = item.Ts >= Now.AddSeconds(-10) && item.Ts < Now.AddSeconds(-5) ? "DOWNED" : "ALIVE";
            if (pilot && item.Ts >= Now.AddSeconds(-9) && item.Ts < Now.AddSeconds(-5))
            { var victim = sample.Players.Single(x => x.UserId == user); victim.IsReviving = true; victim.ReviverUserId = reviver; }
            if (item.Ts < Now.AddSeconds(-5))
            {
                sample.Players.Single(x => x.UserId == reviver).HeldToolInstanceId = "loadout:aid";
                sample.Tools = sample.Tools.Append(new AEDV02ToolSource { InstanceId = "loadout:aid", ToolId = 3, Zone = 0, Location = "Player", Origin = "LobbyLoadout", OwnerUserId = reviver }).ToArray();
            }
            item.ValueJson["data"]["world"] = BsonDocument.Parse(JsonSerializer.Serialize(sample));
        }
        trace.Add(V02Event(f.MatchId, "TEAM_TOOL_LIFECYCLE", 0, Now.AddSeconds(-32), "1.2", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = 598 },
            ["data"] = new BsonDocument { ["action"] = "LOADOUT", ["instanceId"] = "loadout:aid", ["toolId"] = 3, ["zone"] = 0, ["origin"] = "LobbyLoadout", ["ownerUserId"] = reviver.ToString("D") } }));
        trace.Add(V02Event(f.MatchId, "PLAYER_DOWNED", 0, Now.AddSeconds(-10), "1.1", new BsonDocument { ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = 1800 }, ["data"] = new BsonDocument() }, user));
        if (pilot || verifiedDown) trace.Add(V02ImpactEvent(f.MatchId, user, "stalker:1", 1800, 0, Now.AddSeconds(-10)));
        trace.Add(V02Event(f.MatchId, "TEAM_TOOL_LIFECYCLE", 0, Now.AddSeconds(-5), "1.2", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = 2100 },
            ["data"] = new BsonDocument { ["action"] = "CONSUME", ["instanceId"] = "loadout:aid", ["toolId"] = 3, ["zone"] = 0, ["remainingCharges"] = 0, ["ownerUserId"] = reviver.ToString("D") } }));
        trace.Add(V02Event(f.MatchId, "PLAYER_REVIVED", 0, Now.AddSeconds(-5), "1.1", new BsonDocument { ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = 2100 },
            ["data"] = new BsonDocument { ["reviverPlayerId"] = f.Db.MatchPlayerBindings.First(x => x.MatchId == f.MatchId && x.UserId != user).UserId.ToString("D"), ["usedFirstAidKit"] = true } }, user));
        return trace.OrderBy(x => x.Ts).ThenBy(x => x.EventType == "AED_V02_WORLD_SAMPLE" ? 1 : 0).Select((x, i) => V02Event(f.MatchId, x.EventType, i + 1, x.Ts, x.SchemaVersion, x.ValueJson, x.UserId)).ToArray();
    }
    private static TelemetryEventDocument V02Effect(Fixture f, List<TelemetryEventDocument> events, AEDV02DecisionResult approval, string consumer, AEDV02Key key, long tick, long sequence, DateTime time)
    {
        var commit = new AEDV02PlanCommitSource { DecisionId = approval.DecisionId, PlanRevision = approval.PlanRevision,
            PlanFingerprint = approval.PlanFingerprint, ActionFingerprint = approval.ActionFingerprint, AppliedTick = tick };
        events.Add(V02Event(f.MatchId, "AED_V02_PLAN_COMMIT", sequence++, time, "1.3", BsonDocument.Parse(JsonSerializer.Serialize(new
            { context = new { phase = "CORE_COLLECTION", authorityTick = tick }, data = new { commit } }))));
        var effect = new AEDV02EffectSource { DecisionId = approval.DecisionId, PlanRevision = approval.PlanRevision,
            PlanFingerprint = approval.PlanFingerprint, Consumer = consumer, Key = key.ToString(), ObservedValue = new AEDV02Plan(approval.PlanValues).Get(key),
            ObservedTick = tick, NetworkObjectIds = consumer == "StalkerFusionRuntime" ? new[] { "stalker:1" } : Array.Empty<string>() };
        return V02Event(f.MatchId, "AED_V02_ACTION_EFFECT", sequence, time, "1.3", BsonDocument.Parse(JsonSerializer.Serialize(new
            { context = new { phase = "CORE_COLLECTION", authorityTick = tick }, data = new { effect } })));
    }
    private static void V02AppendWindow(Fixture f, List<TelemetryEventDocument> events, AEDV02Plan plan, int revision, long startTick, DateTime started, int count, bool verifiedDown = false)
    {
        var previous = events.Last(x => x.EventType == "AED_V02_WORLD_SAMPLE");
        var user = f.Db.MatchPlayerBindings.First(x => x.MatchId == f.MatchId).UserId;
        var reviver = f.Db.MatchPlayerBindings.First(x => x.MatchId == f.MatchId && x.UserId != user).UserId;
        if (count > 1) events.Add(V02Event(f.MatchId, "TEAM_TOOL_LIFECYCLE", events.Count + 1, started, "1.2", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = startTick },
            ["data"] = new BsonDocument { ["action"] = "PICKUP", ["instanceId"] = "tool:3", ["toolId"] = 3, ["zone"] = 1, ["ownerUserId"] = reviver.ToString("D") } }));
        for (int i = 0; i < count; i++)
        {
            var sample = JsonSerializer.Deserialize<AEDV02WorldSample>(previous.ValueJson["data"]["world"].ToJson())!;
            sample.Tick = startTick + i * 60; sample.PlanRevision = revision; sample.PlanFingerprint = plan.Fingerprint();
            foreach (var stalker in sample.Stalkers) stalker.ConsumerValues = Enumerable.Range(0, 6).Select(index => plan.Get((AEDV02Key)index)).ToArray();
            sample.Stalkers[0].State = count > 1 && i < 20 ? "CHASE" : "SEARCH";
            sample.Stalkers[0].EpisodeId = "chase:2"; sample.Stalkers[0].TargetUserId = count > 1 && i < 20 ? user : null;
            if (count > 1)
            {
                sample.Players.Single(x => x.UserId == reviver).HeldToolInstanceId = i < 25 ? "tool:3" : string.Empty;
                if (i < 25)
                {
                    var aid = sample.Tools.Single(x => x.InstanceId == "tool:3"); aid.Location = "Player"; aid.OwnerUserId = reviver; aid.MarkerId = string.Empty;
                }
                else sample.Tools = sample.Tools.Where(x => x.InstanceId != "tool:3").ToArray();
            }
            if (i == 25) events.Add(V02Event(f.MatchId, "TEAM_TOOL_LIFECYCLE", events.Count + 1, started.AddSeconds(i), "1.2", new BsonDocument {
                ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = sample.Tick },
                ["data"] = new BsonDocument { ["action"] = "CONSUME", ["instanceId"] = "tool:3", ["toolId"] = 3, ["zone"] = 1, ["remainingCharges"] = 0, ["ownerUserId"] = reviver.ToString("D") } }));
            if (i == 20 || i == 25) events.Add(V02Event(f.MatchId, i == 20 ? "PLAYER_DOWNED" : "PLAYER_REVIVED", events.Count + 1,
                started.AddSeconds(i), "1.1", new BsonDocument { ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = sample.Tick },
                    ["data"] = i == 25 ? new BsonDocument { ["reviverPlayerId"] = f.Db.MatchPlayerBindings.First(x => x.MatchId == f.MatchId && x.UserId != user).UserId.ToString("D"), ["usedFirstAidKit"] = true } : new BsonDocument() }, user));
            if (i == 20 && (sample.OpportunityContractVersion == AEDV02PilotOpportunities.Version || verifiedDown))
                events.Add(V02ImpactEvent(f.MatchId, user, sample.Stalkers[0].NetworkId, sample.Tick, events.Count + 1, started.AddSeconds(i)));
            sample.Players.Single(x => x.UserId == user).LifeState = i >= 20 && i < 25 ? "DOWNED" : "ALIVE";
            if (sample.OpportunityContractVersion == AEDV02PilotOpportunities.Version)
            {
                var victim = sample.Players.Single(x => x.UserId == user);
                victim.IsReviving = i >= 21 && i < 25; victim.ReviverUserId = victim.IsReviving ? reviver : null;
            }
            events.Add(V02Event(f.MatchId, "AED_V02_WORLD_SAMPLE", events.Count + 1, started.AddSeconds(i), "1.3", BsonDocument.Parse(JsonSerializer.Serialize(new
                { context = new { phase = "CORE_COLLECTION", authorityTick = sample.Tick, occurrenceKey = "world:" + sample.Tick }, data = new { world = sample } }))));
        }
    }
    private static TelemetryEventDocument V02ImpactEvent(Guid match, Guid user, string entity, long tick, long sequence, DateTime time) =>
        V02Event(match, "AED_V02_CAUSAL_IMPACT", sequence, time, "1.3", BsonDocument.Parse(JsonSerializer.Serialize(new {
            context = new { phase = "CORE_COLLECTION", authorityTick = tick }, data = new { impact = new AEDV02CausalImpact {
                UserId = user, Kind = "STALKER_DOWN", EntityId = entity, Tick = tick, UntilTick = tick } } })));
    private sealed class MutableV02Clock(DateTime value) : TimeProvider
    { public DateTime UtcNow = value; public override DateTimeOffset GetUtcNow() => new(UtcNow); }
    private sealed class MutableV02Repository(List<TelemetryEventDocument> events) : ITelemetryEventRepository
    {
        public Task<IReadOnlyList<TelemetryEventDocument>> LoadAcceptedMatchEventsAsync(Guid matchId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<TelemetryEventDocument>>(events.Where(x => x.MatchId == matchId).ToArray());
        public Task EnsureIndexesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<TelemetryWriteResult> AtomicCommitBatchAsync(IReadOnlyCollection<TelemetryEventDocument> items, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<TelemetryWriteResult> InsertBatchAsync(IReadOnlyCollection<TelemetryEventDocument> items, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TelemetryWriteItemResult>> LoadConflictsAsync(IReadOnlyCollection<TelemetryEventDocument> items, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<Guid, TelemetryMatchBoundary>> LoadMatchBoundariesAsync(IReadOnlyCollection<Guid> matchIds, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
