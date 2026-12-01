using System.Text.Json;
using System.Text.Json.Nodes;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.Api.DTOs.Telemetry;
using EchoProtocol.Api.Data.Telemetry;
using MongoDB.Bson;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class TelemetryServiceTests
{
    internal static async Task<TelemetryEventDocument[]> IngestV02Trace(Guid match, IEnumerable<TelemetryEventDocument> documents, DateTime asOf,
        EchoProtocol.Api.Services.Interfaces.IMatchAuthorityService? authority = null, Guid caller = default,
        ITelemetryEventRepository? storage = null, int teamSize = 1)
    {
        var fakeRepository = storage is null ? new FakeTelemetryEventRepository() : null;
        var repository = storage ?? fakeRepository!;
        var rows = documents.OrderBy(x => x.EventSequence).ToArray();
        var batch = new TelemetryBatchRequest();
        if (!rows.Any(x => x.EventType == "MATCH_STARTED"))
        {
            batch = CreateMatchStarted(match, researchCaptureEnabled: true, teamSize: teamSize);
            batch.Events[0].Ts = JsonSerializer.SerializeToElement(asOf.AddSeconds(-61).ToString("O"));
        }
        int offset = batch.Events.Count;
        foreach (var row in rows)
        {
            var value = row.ValueJson.DeepClone().AsBsonDocument;
            value["context"]["eventSequence"] = row.EventSequence + offset;
            batch.Events.Add(new TelemetryEventRequest { Id = row.Id, MatchId = match, UserId = row.UserId, EventType = row.EventType,
                Ts = JsonSerializer.SerializeToElement(row.Ts.ToString("O")), SchemaVersion = row.SchemaVersion, ReasonCode = row.ReasonCode,
                ValueJson = JsonSerializer.Deserialize<JsonElement>(value.ToJson()) });
        }
        var service = new EchoProtocol.Api.Services.TelemetryService(repository, authority ?? new FakeMatchAuthorityService { IsTelemetryDelegationAllowed = true },
            Microsoft.Extensions.Options.Options.Create(new EchoProtocol.Api.Configurations.MongoDbSettings {
                MaxBatchSize = 500, MaxValueJsonBytes = 32768, MaxFutureSkewMinutes = 5, MaxEventAgeDays = 7 }), new V02TraceClock(asOf));
        var result = await service.IngestBatchAsync(batch, caller == Guid.Empty ? Guid.NewGuid() : caller, CancellationToken.None);
        Assert.True(result.IsSuccess, result.Message);
        Assert.All(result.Data!.Items, item => Assert.True(
            item.Status is TelemetryAckStatuses.Accepted or TelemetryAckStatuses.DuplicateAlreadyAccepted,
            item.Id + ":" + item.RejectReason));
        return fakeRepository is not null
            ? fakeRepository.InsertedEvents.OrderBy(x => x.EventSequence).ToArray()
            : (await repository.LoadAcceptedMatchEventsAsync(match)).OrderBy(x => x.EventSequence).ToArray();
    }
    private sealed class V02TraceClock(DateTime now) : TimeProvider { public override DateTimeOffset GetUtcNow() => new(now); }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData("legacy", true)]
    [InlineData("blocked", true)]
    [InlineData("missing-required", false)]
    [InlineData("unknown-field", false)]
    [InlineData("open-door", false)]
    [InlineData("null-door", false)]
    public async Task V02_Ingestion_OnlyDoorObservationMayBeOmittedFromThreat(string mode, bool accepted)
    {
        var repo = new FakeTelemetryEventRepository();
        var batch = CreateMatchStarted(researchCaptureEnabled: true);
        var match = batch.Events[0].MatchId;
        batch.Events.Add(CreatePhaseStarted(match, 2));
        var item = V02Telemetry(match, "WORLD");
        var json = JsonNode.Parse(item.ValueJson.GetRawText())!;
        var world = json["data"]!["world"]!;
        var userId = world["Players"]![0]!["UserId"]!.GetValue<string>();
        var stalker = JsonSerializer.SerializeToNode(new AEDV02ThreatSource
        {
            NetworkId = "stalker:1", State = "CHASE", EpisodeId = "chase:1", TargetUserId = Guid.Parse(userId), Zone = 1,
            DoorBlockerId = "door"
        })!.AsObject();
        var minion = JsonSerializer.SerializeToNode(new AEDV02ThreatSource { NetworkId = "minion:1", State = "IDLE", Zone = 1 })!.AsObject();
        if (mode != "blocked" && mode != "open-door" && mode != "null-door")
        {
            stalker.Remove("DoorBlockerId");
            minion.Remove("DoorBlockerId");
        }
        if (mode == "missing-required") stalker.Remove("State");
        if (mode == "unknown-field") stalker["Untrusted"] = true;
        if (mode == "null-door") stalker["DoorBlockerId"] = null;
        world["Stalkers"] = new JsonArray(stalker);
        world["Minions"] = new JsonArray(minion);
        world["Doors"] = new JsonArray(new JsonObject { ["DoorId"] = "door", ["State"] = mode == "open-door" ? "OPEN" : "CLOSED_UNLOCKED" });
        item.ValueJson = JsonSerializer.SerializeToElement(json);
        batch.Events.Add(item);

        var result = await CreateService(repo).IngestBatchAsync(batch, Guid.NewGuid(), CancellationToken.None);

        Assert.True(result.IsSuccess, result.Message);
        Assert.Equal(accepted ? TelemetryAckStatuses.Accepted : TelemetryAckStatuses.PermanentlyRejected, result.Data!.Items[2].Status);
        if (accepted)
        {
            var stored = Assert.Single(repo.InsertedEvents, x => x.Id == item.Id);
            var sample = JsonSerializer.Deserialize<AEDV02WorldSample>(stored.ValueJson["data"]["world"].ToJson())!;
            Assert.Equal(mode == "blocked" ? "door" : string.Empty, Assert.Single(sample.Stalkers).DoorBlockerId);
        }
    }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData("EXCLUSION", "NONE", false)]
    [InlineData("EXCLUSION", "TRUST_ME", false)]
    [InlineData("SEAL", "VERIFIED", false)]
    [InlineData("SEAL", "DEBUG_GOD_MODE", false)]
    [InlineData("SEAL", "NONE", true)]
    public async Task V02_CaptureMetadataRejectsUnknownKindsAndSelfCertification(string kind, string exclusion, bool injectedFlag)
    {
        var repository = new FakeTelemetryEventRepository();
        var batch = CreateMatchStarted(researchCaptureEnabled: true);
        var match = batch.Events[0].MatchId;
        batch.Events.Add(CreatePhaseStarted(match, 2));
        var item = V02Telemetry(match, kind);
        var root = JsonNode.Parse(item.ValueJson.GetRawText())!;
        root["data"]!["exclusion"] = exclusion;
        if (injectedFlag) root["data"]!["verified"] = true;
        item.ValueJson = JsonSerializer.SerializeToElement(root);
        batch.Events.Add(item);
        var result = await CreateService(repository).IngestBatchAsync(batch, Guid.NewGuid(), CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Equal(TelemetryAckStatuses.PermanentlyRejected, result.Data!.Items[2].Status);
        Assert.DoesNotContain(repository.InsertedEvents, x => x.Id == item.Id);
    }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData("WORLD")]
    [InlineData("EFFECT")]
    [InlineData("CARRIER")]
    [InlineData("EXCLUSION")]
    [InlineData("GOD_MODE")]
    [InlineData("SEAL")]
    public async Task V02_Ingestion_AcceptsVersionedSourcesAndDeduplicatesReplay(string kind)
    {
        var repo = new FakeTelemetryEventRepository();
        var batch = CreateMatchStarted(researchCaptureEnabled: true);
        var match = batch.Events[0].MatchId;
        batch.Events.Add(CreatePhaseStarted(match, 2));
        batch.Events.Add(V02Telemetry(match, kind));
        var service = CreateService(repo);
        var caller = Guid.NewGuid();
        var accepted = await service.IngestBatchAsync(batch, caller, CancellationToken.None);
        Assert.True(accepted.IsSuccess, accepted.Message);
        Assert.True(accepted.Data!.Items[2].Status == TelemetryAckStatuses.Accepted, accepted.Data.Items[2].RejectReason);
        var stored = Assert.Single(repo.InsertedEvents, x => x.Id == batch.Events[2].Id);
        Assert.Equal(match, stored.MatchId);
        Assert.Equal(batch.Events[2].UserId, stored.UserId);
        Assert.Equal(batch.Events[2].EventType, stored.EventType);
        Assert.Equal(batch.Events[2].SchemaVersion, stored.SchemaVersion);
        Assert.False(string.IsNullOrWhiteSpace(stored.SemanticFingerprint));
        repo.Boundaries[match] = new TelemetryMatchBoundary(true, null);
        repo.ConflictResults[batch.Events[2].Id] = new TelemetryWriteItemResult(batch.Events[2].Id, TelemetryWriteStatus.DuplicateAlreadyAccepted);
        var replay = await service.IngestBatchAsync(new TelemetryBatchRequest { Events = [batch.Events[2]] }, caller, CancellationToken.None);
        Assert.Equal(TelemetryAckStatuses.DuplicateAlreadyAccepted, replay.Data!.Items[0].Status);
        Assert.Single(repo.InsertedEvents, x => x.Id == batch.Events[2].Id);
    }

    [Theory, Trait("Category", "AEDV02")]
    [InlineData("unknown-root")]
    [InlineData("unknown-context")]
    [InlineData("unknown-data")]
    [InlineData("unknown-source-field")]
    [InlineData("capture-disabled")]
    [InlineData("context-capture-disabled")]
    [InlineData("fixed-mode")]
    [InlineData("difficulty")]
    [InlineData("wrong-tick")]
    [InlineData("null-player")]
    [InlineData("invalid-door")]
    [InlineData("effect-future-tick")]
    [InlineData("missing-objective-state")]
    [InlineData("missing-caught-state")]
    public async Task V02_Ingestion_RejectsMalformedSources(string failure)
    {
        var repo = new FakeTelemetryEventRepository();
        var batch = CreateMatchStarted(researchCaptureEnabled: failure != "capture-disabled");
        var match = batch.Events[0].MatchId;
        batch.Events.Add(CreatePhaseStarted(match, 2));
        var item = V02Telemetry(match, failure == "effect-future-tick" ? "EFFECT" : "WORLD");
        var json = JsonNode.Parse(item.ValueJson.GetRawText())!;
        switch (failure)
        {
            case "unknown-root": json["verified"] = true; break;
            case "unknown-context": json["context"]!["verified"] = true; break;
            case "unknown-data": json["data"]!["verified"] = true; break;
            case "unknown-source-field": json["data"]!["world"]!["Verified"] = true; break;
            case "context-capture-disabled": json["context"]!["researchCaptureEnabled"] = false; break;
            case "fixed-mode": json["data"]!["world"]!["ResolutionMode"] = "Fixed"; break;
            case "difficulty": json["data"]!["world"]!["Difficulty"] = "Hard"; break;
            case "wrong-tick": json["data"]!["world"]!["Tick"] = 43; break;
            case "null-player": json["data"]!["world"]!["Players"]![0] = null; break;
            case "invalid-door": json["data"]!["world"]!["Doors"] = new JsonArray(new JsonObject { ["DoorId"] = "door", ["State"] = "TRUST_ME" }); break;
            case "effect-future-tick": json["data"]!["effect"]!["ObservedTick"] = 43; break;
            case "missing-objective-state": json["data"]!["world"]!["Players"]![0]!.AsObject().Remove("ObjectiveState"); break;
            case "missing-caught-state": json["data"]!["world"]!["Players"]![0]!.AsObject().Remove("IsCaught"); break;
        }
        item.ValueJson = JsonSerializer.SerializeToElement(json);
        batch.Events.Add(item);
        var result = await CreateService(repo).IngestBatchAsync(batch, Guid.NewGuid(), CancellationToken.None);
        Assert.True(result.IsSuccess);
        Assert.Equal(TelemetryAckStatuses.PermanentlyRejected, result.Data!.Items[2].Status);
        Assert.DoesNotContain(repo.InsertedEvents, x => x.Id == item.Id);
    }

    private static TelemetryEventRequest V02Telemetry(Guid match, string kind)
    {
        var item = CreateP8ToolEvent(match, "1.3");
        var root = JsonNode.Parse(item.ValueJson.GetRawText())!;
        if (kind == "WORLD")
        {
            item.EventType = "AED_V02_WORLD_SAMPLE";
            root["data"] = new JsonObject { ["world"] = JsonSerializer.SerializeToNode(new AEDV02WorldSample
            {
                ResolutionMode = "Adaptive", Difficulty = "Normal", Tick = 42, TickRate = 60,
                PhaseOrdinal = 1, PhaseName = "CORE_COLLECTION", LogicalPhase = 1, Zone = 1, PlanRevision = 1,
                PlanFingerprint = AEDV02Plan.Normal().Fingerprint(), RosterIdentity = AEDV02Plan.Hash("roster"), SceneManifestFingerprint = AEDV02Plan.Hash("scene"),
                Players = [new AEDV02PlayerSource { UserId = Guid.NewGuid(), LifeState = "ALIVE", HideSpotId = ulong.MaxValue.ToString() }]
            }) };
        }
        else if (kind == "EFFECT")
        {
            item.EventType = "AED_V02_ACTION_EFFECT";
            root["data"] = new JsonObject { ["effect"] = JsonSerializer.SerializeToNode(new AEDV02EffectSource
            {
                DecisionId = Guid.NewGuid(), PlanRevision = 1, PlanFingerprint = AEDV02Plan.Normal().Fingerprint(),
                Consumer = "StalkerFusionRuntime", Key = "ChaseSpeed", ObservedValue = 7.5, ObservedTick = 42, NetworkObjectIds = ["stalker:1"]
            }) };
        }
        else if (kind == "CARRIER")
        {
            item.EventType = "AED_V02_TOOL_CARRIER";
            root["data"] = new JsonObject { ["carrier"] = JsonSerializer.SerializeToNode(new AEDV02ToolCarrierSource {
                ToolInstanceId = "drop:tool", MinionNetworkId = "minion:1", Action = "STEAL", Tick = 42 }) };
        }
        else
        {
            item.EventType = kind == "SEAL" ? "AED_V02_CAPTURE_SEAL" : "AED_V02_CAPTURE_EXCLUDED";
            root["data"] = new JsonObject { ["exclusion"] = kind switch
            {
                "SEAL" => "NONE", "GOD_MODE" => "DEBUG_GOD_MODE", _ => "DEBUG_GAMEPLAY"
            } };
        }
        item.ValueJson = JsonSerializer.SerializeToElement(root);
        return item;
    }
}
