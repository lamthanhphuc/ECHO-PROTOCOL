using System.Text.Json;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.Api.Configurations;
using EchoProtocol.Api.Data.Telemetry;
using EchoProtocol.Api.DTOs.Scenarios;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed partial class ScenarioServiceTests
{
    [Fact, Trait("Category", "AEDV02")]
    public async Task V02_ResourceGradeBoundaryApprovesAndReceiptsFutureReservation()
    {
        await using var f = await ValidV02Fixture();
        var scenario = (await f.Service.ResolvePreMatchAsync(f.HostId, f.MatchId, AdaptiveRequest())).Data!;
        var (baseline, originalRequest) = await V02WorldEvidence(f, geometry: true, planRevision: 1, pilot: true);
        var content = f.Db.AEDV02SceneContents.Single(x => x.Fingerprint == originalRequest.SceneManifestFingerprint);
        var manifest = JsonSerializer.Deserialize<AEDV02SceneManifest>(content.ManifestJson)!;
        manifest.MinimumToolSpacing = 0;
        int[] types = [1, 2, 3, 4, 6];
        var oldMarkers = new List<AEDV02SceneMarker>();
        var newMarkers = new List<AEDV02SceneMarker>();
        foreach (int zone in new[] { 2, 3 })
            for (int i = 0; i < types.Length; i++)
            {
                int tool = types[i]; double x = zone == 2 ? 2 : 5, z = 1 + i * .5;
                oldMarkers.Add(new AEDV02SceneMarker { Id = AEDV02Plan.Hash($"old:{zone}:{tool}"), Zone = zone, Kind = "TOOL",
                    AllowedToolIds = [tool], ResourceRole = "SideRoom", X = x + .5, Z = z });
                newMarkers.Add(new AEDV02SceneMarker { Id = AEDV02Plan.Hash($"new:{zone}:{tool}"), Zone = zone, Kind = "TOOL",
                    AllowedToolIds = [tool], ResourceRole = "MainRoute", X = x, Z = z });
            }
        manifest.Markers = manifest.Markers.Concat(new[] {
            new AEDV02SceneMarker { Id = "Z2_ENTRY", Zone = 2, Kind = "ENTRY", X = 1, Z = 1 },
            new AEDV02SceneMarker { Id = "Z3_ENTRY", Zone = 3, Kind = "ENTRY", X = 4, Z = 1 }
        }).Concat(oldMarkers).Concat(newMarkers).ToArray();
        var sceneJson = JsonSerializer.Serialize(manifest); var scene = AEDV02Plan.Hash(sceneJson);
        f.Db.AEDV02SceneContents.Add(new() { Fingerprint = scene, SceneVersion = manifest.SceneVersion,
            ManifestJson = sceneJson, RegisteredAtUtc = Now });
        f.Db.MatchAuthorityBindings.Single(x => x.MatchId == f.MatchId).Status = MatchAuthorityStatus.Lobby;
        await f.Db.SaveChangesAsync();
        var events = new List<TelemetryEventDocument>(); var clock = new MutableV02Clock(Now.AddSeconds(-31));
        var repository = new MutableV02Repository(events);
        var verifier = new AEDV02SourceVerifier(f.Db, repository, clock);
        var service = new AEDV02DecisionService(f.Db, verifier, repository, clock, Options.Create(new AEDV02PilotSettings { Enabled = true }));
        var initial = await service.SubmitAsync(f.HostId, f.MatchId, V02Request(f, scenario, scene, AEDV02Plan.Normal(), 0, null, 0));
        Assert.True(initial.IsSuccess, initial.Message); Assert.Equal("APPROVED", initial.Data!.ApprovalStatus);
        f.Db.MatchAuthorityBindings.Single(x => x.MatchId == f.MatchId).Status = MatchAuthorityStatus.InMatch;
        await f.Db.SaveChangesAsync();

        var user = f.Db.MatchPlayerBindings.First(x => x.MatchId == f.MatchId).UserId;
        var impact = new AEDV02CausalImpact { UserId = user, Kind = "MINION_TOOL_LOSS", EntityId = "minion:1",
            ToolInstanceId = "stolen:3", ToolId = 3, Tick = 1020, UntilTick = 2820 };
        var impactEvent = V02Event(f.MatchId, "AED_V02_CAUSAL_IMPACT", 0, Now.AddSeconds(-23), "1.3",
            BsonDocument.Parse(JsonSerializer.Serialize(new { context = new { phase = "CORE_COLLECTION", authorityTick = 1020 },
                data = new { impact } })));
        var oldReservations = oldMarkers.Select(x => new AEDV02SupplyReservation { Zone = x.Zone,
            ToolId = x.AllowedToolIds.Single(), MarkerId = x.Id }).ToArray();
        events.AddRange(baseline.Where(x => x.EventType != "AED_V02_WORLD_SAMPLE"));
        events.Add(V02Event(f.MatchId, "MINION_LIFECYCLE", 0, Now.AddSeconds(-31), "1.2", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = 599 },
            ["data"] = new BsonDocument { ["networkInstanceId"] = "minion:1", ["zone"] = 1, ["state"] = "SPAWNED" } }));
        events.Add(V02Event(f.MatchId, "TEAM_TOOL_LIFECYCLE", 0, Now.AddSeconds(-25), "1.2", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = 900 },
            ["data"] = new BsonDocument { ["action"] = "PICKUP", ["instanceId"] = "tool:3", ["toolId"] = 3,
                ["zone"] = 1, ["ownerUserId"] = user.ToString("D") } }));
        events.Add(V02Event(f.MatchId, "TEAM_TOOL_LIFECYCLE", 0, Now.AddSeconds(-23), "1.2", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = 1020 },
            ["data"] = new BsonDocument { ["action"] = "DROP", ["instanceId"] = "stolen:3", ["parentInstanceId"] = "tool:3",
                ["toolId"] = 3, ["zone"] = 1, ["ownerUserId"] = user.ToString("D"), ["remainingCharges"] = BsonNull.Value } }));
        var carrier = new AEDV02ToolCarrierSource { ToolInstanceId = "stolen:3", MinionNetworkId = "minion:1", Action = "STEAL", Tick = 1020 };
        events.Add(V02Event(f.MatchId, "AED_V02_TOOL_CARRIER", 0, Now.AddSeconds(-23), "1.3", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = 1020 },
            ["data"] = new BsonDocument { ["carrier"] = BsonDocument.Parse(JsonSerializer.Serialize(carrier)) } }));
        events.Add(impactEvent);
        var initialEffect = V02Effect(f, events, initial.Data, "AEDPolicyEnvelope", AEDV02Key.CabinetAmbushEnabled,
            599, events.Count + 1, Now.AddSeconds(-30.5));
        events.Add(initialEffect);
        AEDV02WorldSample? lastWorld = null;
        foreach (var frame in baseline.Where(x => x.EventType == "AED_V02_WORLD_SAMPLE"))
        {
            var world = JsonSerializer.Deserialize<AEDV02WorldSample>(frame.ValueJson["data"]["world"].ToJson())!;
            world.SceneManifestFingerprint = scene;
            world.Players.Single(x => x.UserId == user).X = 2; world.Players.Single(x => x.UserId == user).Z = 3;
            world.Minions = [new AEDV02ThreatSource { NetworkId = "minion:1",
                State = world.Tick == 660 ? "TRACK" : world.Tick is >= 720 and < 1020 ? "HARASS" : "IDLE",
                Zone = 1, TargetUserId = world.Tick is >= 660 and < 1020 ? user : null, EpisodeId = "minion:episode" }];
            world.Supply = new AEDV02SupplySource { SpawnedZones = [1], Reservations = oldReservations };
            var aid = world.Tools.Single(x => x.ToolId == 3);
            if (world.Tick is >= 900 and < 1020)
            { aid.Location = "Player"; aid.MarkerId = string.Empty; aid.OwnerUserId = user; world.Players.Single(x => x.UserId == user).HeldToolInstanceId = aid.InstanceId; }
            if (world.Tick >= 1020)
            {
                aid.InstanceId = "stolen:3"; aid.Origin = "PlayerDrop"; aid.Location = "World";
                aid.MarkerId = string.Empty; aid.OwnerUserId = null; aid.CarrierMinionId = "minion:1";
                var recipient = world.Players.Single(x => x.UserId == user);
                recipient.RequiredToolId = 3; recipient.ResourceCauseEventId = impactEvent.Id.ToString("D");
            }
            Assert.True(world.IsValid());
            frame.ValueJson["data"]["world"] = BsonDocument.Parse(JsonSerializer.Serialize(world));
            events.Add(frame); lastWorld = world;
        }
        for (int i = 1; i <= 7; i++)
        {
            var world = JsonSerializer.Deserialize<AEDV02WorldSample>(JsonSerializer.Serialize(lastWorld))!;
            world.Tick = 2400 + i * 60;
            events.Add(V02Event(f.MatchId, "AED_V02_WORLD_SAMPLE", 0, Now.AddSeconds(i), "1.3",
                BsonDocument.Parse(JsonSerializer.Serialize(new { context = new { phase = "CORE_COLLECTION", authorityTick = world.Tick }, data = new { world } }))));
        }
        static void Order(List<TelemetryEventDocument> items)
        {
            var ordered = items.OrderBy(x => x.Ts).ThenBy(x => x.EventType == "AED_V02_WORLD_SAMPLE" ? 1 : 0)
                .Select((x, i) =>
                {
                    var value = x.ValueJson.DeepClone().AsBsonDocument;
                    value["context"]["eventSequence"] = i + 1;
                    return new TelemetryEventDocument { Id = x.Id, MatchId = x.MatchId, UserId = x.UserId, EventType = x.EventType,
                        EventSequence = i + 1, Ts = x.Ts, SchemaVersion = x.SchemaVersion, ReasonCode = x.ReasonCode,
                        ValueJson = value, SemanticFingerprint = AEDV02Plan.Hash(value.ToJson()), IngestedAt = x.IngestedAt };
                }).ToArray();
            items.Clear(); items.AddRange(ordered);
        }
        Order(events);
        clock.UtcNow = Now.AddSeconds(10);
        var accepted = await TelemetryServiceTests.IngestV02Trace(f.MatchId, events, clock.UtcNow, V02TelemetryAuthority(f), f.HostId);
        events.Clear(); events.AddRange(accepted);
        var initialReceipt = await service.ConfirmAsync(f.HostId, f.MatchId, initial.Data.DecisionId,
            new AEDV02ReceiptRequest(Guid.NewGuid(), initialEffect.Id, 1, initial.Data.PlanFingerprint, 599));
        Assert.True(initialReceipt.IsSuccess, initialReceipt.Message);
        var sourceRequest = new AEDV02SourceRequest(1, 600, 2820, scene);
        var verified = await verifier.VerifyAsync(f.MatchId, sourceRequest);
        Assert.True(verified.IsSuccess, verified.Message);
        Assert.Contains(verified.Data!.ResolvedOpportunities!, x => x.Id == "Minion:minion:1:minion:episode" &&
            x.UserId == user && x.Resolution == "Failure" && x.StartTick == 720 && x.EndTick == 1020);
        Assert.Contains(verified.Data!.ResourceNeeds!, x => x.UserId == user && x.CauseEventId == impactEvent.Id && x.ToolId == 3 && !x.Downed);
        var proposed = newMarkers.Select(marker => new AEDV02ProposedReservation { Zone = marker.Zone,
            ToolId = marker.AllowedToolIds.Single(), MarkerId = marker.Id }).ToArray();
        var plan = AEDV02Plan.Normal().With(AEDV02Key.ResourceGrade, 1);
        var boundary = V02Request(f, scenario, scene, plan, 1, verified.Data, 0) with {
            DecisionPoint = "PHASE_BOUNDARY", WindowId = AEDV02Plan.WindowId(f.MatchId, verified.Data.PhaseOrdinal,
                AEDV02DecisionPoint.PHASE_BOUNDARY, 0, verified.Data.StartTick, verified.Data.EndTick, verified.Data.Fingerprint),
            TargetPhaseName = "ZONE_2_OBJECTIVE", ProposedReservations = proposed };
        var approval = await service.SubmitAsync(f.HostId, f.MatchId, boundary);
        Assert.True(approval.IsSuccess, approval.Message); Assert.Equal("APPROVED", approval.Data!.ApprovalStatus);
        var appliedEffect = V02Effect(f, events, approval.Data, "TeamToolWorldSpawn", AEDV02Key.ResourceGrade,
            2880, events.Count + 1, Now.AddSeconds(11));
        events.Add(appliedEffect);
        events.Add(V02Event(f.MatchId, "PHASE_COMPLETED", events.Count + 1, Now.AddSeconds(11.1), "1.1", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "CORE_COLLECTION", ["authorityTick"] = 2880 }, ["data"] = new BsonDocument() }));
        events.Add(V02Event(f.MatchId, "PHASE_STARTED", events.Count + 1, Now.AddSeconds(11.25), "1.1", new BsonDocument {
            ["context"] = new BsonDocument { ["phase"] = "ZONE_2_OBJECTIVE", ["authorityTick"] = 2880 }, ["data"] = new BsonDocument() }));
        var beforeSpawn = JsonSerializer.Deserialize<AEDV02WorldSample>(JsonSerializer.Serialize(lastWorld))!;
        beforeSpawn.Tick = 2880; beforeSpawn.PhaseOrdinal = 2; beforeSpawn.PhaseName = "ZONE_2_OBJECTIVE";
        beforeSpawn.LogicalPhase = 2; beforeSpawn.Zone = 2; beforeSpawn.PlanRevision = 2;
        beforeSpawn.PlanFingerprint = plan.Fingerprint();
        beforeSpawn.Players.Single(x => x.UserId == user).RequiredToolId = 0;
        beforeSpawn.Players.Single(x => x.UserId == user).ResourceCauseEventId = string.Empty;
        Assert.True(beforeSpawn.IsValid());
        events.Add(V02Event(f.MatchId, "AED_V02_WORLD_SAMPLE", events.Count + 1, Now.AddSeconds(11.3), "1.3",
            BsonDocument.Parse(JsonSerializer.Serialize(new { context = new { phase = beforeSpawn.PhaseName, authorityTick = beforeSpawn.Tick },
                data = new { world = beforeSpawn } }))));
        clock.UtcNow = Now.AddSeconds(11.4);
        accepted = await TelemetryServiceTests.IngestV02Trace(f.MatchId, events, clock.UtcNow, V02TelemetryAuthority(f), f.HostId);
        events.Clear(); events.AddRange(accepted);
        var premature = await service.ConfirmAsync(f.HostId, f.MatchId, approval.Data.DecisionId,
            new AEDV02ReceiptRequest(Guid.NewGuid(), appliedEffect.Id, 2, approval.Data.PlanFingerprint, 2880));
        Assert.False(premature.IsSuccess);
        Assert.Equal("HOLD_SUPPLY_RESERVATION_SOURCE_REQUIRED", premature.Message);
        foreach (var marker in newMarkers.Where(x => x.Zone == 2))
            events.Add(V02Event(f.MatchId, "TEAM_TOOL_LIFECYCLE", events.Count + 1, Now.AddSeconds(11.5), "1.2", new BsonDocument {
                ["context"] = new BsonDocument { ["phase"] = "ZONE_2_OBJECTIVE", ["authorityTick"] = 2881 },
                ["data"] = new BsonDocument { ["action"] = "SPAWN", ["instanceId"] = "z2:tool:" + marker.AllowedToolIds.Single(),
                    ["toolId"] = marker.AllowedToolIds.Single(), ["zone"] = 2, ["origin"] = "WorldSpawn" } }));
        var after = JsonSerializer.Deserialize<AEDV02WorldSample>(JsonSerializer.Serialize(lastWorld))!;
        after.Tick = 2940; after.PhaseOrdinal = 2; after.PhaseName = "ZONE_2_OBJECTIVE"; after.LogicalPhase = 2; after.Zone = 2;
        after.PlanRevision = 2; after.PlanFingerprint = plan.Fingerprint();
        after.Players.Single(x => x.UserId == user).RequiredToolId = 0;
        after.Players.Single(x => x.UserId == user).ResourceCauseEventId = string.Empty;
        after.Supply = new AEDV02SupplySource { ReservationGrade = 1, SpawnedZones = [1, 2],
            Reservations = newMarkers.Where(x => x.Zone == 3).Select(marker => new AEDV02SupplyReservation {
                Zone = 3, ToolId = marker.AllowedToolIds.Single(), MarkerId = marker.Id,
                EntryPath = [[4, 0, 1], [marker.X, marker.Y, marker.Z]] }).ToArray() };
        after.Tools = after.Tools.Concat(newMarkers.Where(x => x.Zone == 2).Select(marker => new AEDV02ToolSource {
            InstanceId = "z2:tool:" + marker.AllowedToolIds.Single(), ToolId = marker.AllowedToolIds.Single(),
            Zone = 2, Origin = "WorldSpawn", Location = "World", MarkerId = marker.Id, X = marker.X, Y = marker.Y, Z = marker.Z
        })).ToArray();
        Assert.True(after.IsValid());
        events.Add(V02Event(f.MatchId, "AED_V02_WORLD_SAMPLE", events.Count + 1, Now.AddSeconds(12), "1.3",
            BsonDocument.Parse(JsonSerializer.Serialize(new { context = new { phase = after.PhaseName, authorityTick = after.Tick },
                data = new { world = after } }))));
        clock.UtcNow = Now.AddSeconds(13);
        accepted = await TelemetryServiceTests.IngestV02Trace(f.MatchId, events, clock.UtcNow, V02TelemetryAuthority(f), f.HostId);
        events.Clear(); events.AddRange(accepted);
        var receipt = await service.ConfirmAsync(f.HostId, f.MatchId, approval.Data.DecisionId,
            new AEDV02ReceiptRequest(Guid.NewGuid(), appliedEffect.Id, 2, approval.Data.PlanFingerprint, 2880));
        Assert.True(receipt.IsSuccess, receipt.Message); Assert.Equal("APPLIED", receipt.Data!.ApplyStatus);
    }
}
