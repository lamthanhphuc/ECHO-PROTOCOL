using System.Text.Json;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.Api.Data.Telemetry;
using MongoDB.Bson;

namespace EchoProtocol.Api.Services;

public sealed partial class AEDV02SourceVerifier
{
    internal static bool TryReadImpacts(IReadOnlyList<TelemetryEventDocument> accepted,
        List<(TelemetryEventDocument Event, AEDV02WorldSample Sample)> frames, out Dictionary<Guid, AEDV02CausalImpact> impacts)
    {
        impacts = new();
        var latest = frames[^1].Sample;
        var referenced = frames.SelectMany(x => x.Sample.Players).SelectMany(x => new[] { x.ObjectiveCauseEventId, x.ResourceCauseEventId })
            .Where(x => x.Length != 0).ToHashSet();
        var occurrences = accepted.Where(x => x.EventType == "AED_V02_CAUSAL_IMPACT" &&
            (referenced.Contains(x.Id.ToString("D")) || x.EventSequence >= frames[0].Event.EventSequence && x.EventSequence <= frames[^1].Event.EventSequence)).ToArray();
        var windowSamples = new Dictionary<Guid, AEDV02WorldSample>();
        foreach (var frame in frames)
            if (!windowSamples.TryAdd(frame.Event.Id, frame.Sample)) return false;
        var history = occurrences.Length == 0 ? [] : accepted.Where(x => x.EventType == "AED_V02_WORLD_SAMPLE" && x.EventSequence <= frames[^1].Event.EventSequence)
            .Select(x => (Event: x, World: windowSamples.TryGetValue(x.Id, out var sample)
                ? sample : JsonSerializer.Deserialize<AEDV02WorldSample>(x.ValueJson["data"]["world"].ToJson())!))
            .Where(x => x.World?.IsValid() == true && x.World.PhaseOrdinal == latest.PhaseOrdinal && x.World.RosterIdentity == latest.RosterIdentity &&
                x.World.SceneManifestFingerprint == latest.SceneManifestFingerprint && x.World.EvidenceExclusion.Length == 0).ToArray();
        foreach (var item in occurrences)
        {
            AEDV02CausalImpact? impact;
            try { impact = JsonSerializer.Deserialize<AEDV02CausalImpact>(item.ValueJson["data"]["impact"].ToJson()); }
            catch (JsonException) { return false; }
            if (item.SchemaVersion != "1.3" || impact == null || !impact.IsValid() || impact.Tick != item.ValueJson["context"]["authorityTick"].ToInt64() ||
                item.ValueJson["context"]["phase"] != latest.PhaseName || !latest.Players.Any(x => x.UserId == impact.UserId)) return false;
            var before = history.Where(x => x.Event.EventSequence < item.EventSequence && x.World.Tick <= impact.Tick).OrderByDescending(x => x.World.Tick).FirstOrDefault();
            var after = history.Where(x => x.Event.EventSequence > item.EventSequence && x.World.Tick >= impact.Tick).OrderBy(x => x.World.Tick).FirstOrDefault();
            // An unobserved onset is not a verified cause; a later retry can reconcile it once the after sample arrives.
            if (before.World == null || after.World == null || impact.Tick - before.World.Tick > latest.TickRate * 2 ||
                after.World.Tick - impact.Tick > latest.TickRate * 2) return false;
            var victim = before.World.Players.SingleOrDefault(x => x.UserId == impact.UserId);
            var consequence = after.World.Players.SingleOrDefault(x => x.UserId == impact.UserId);
            if (victim == null || consequence == null || victim.LifeState != "ALIVE" ||
                impact.ObjectiveUnitId.Length != 0 && (victim.ObjectiveUnitId != impact.ObjectiveUnitId || victim.ObjectiveState != "OPERATING")) return false;
            var actors = impact.Kind == "STALKER_DOWN" ? before.World.Stalkers : before.World.Minions;
            if (!actors.Any(x => x.NetworkId == impact.EntityId && x.TargetUserId == impact.UserId && x.State is "CHASE" or "ATTACK" or "TRACK" or "HARASS")) return false;
            if (impact.Kind == "STALKER_DOWN" && !accepted.Any(x => x.EventType == "PLAYER_DOWNED" && x.UserId == impact.UserId &&
                x.ValueJson["context"]["authorityTick"].ToInt64() == impact.Tick && x.EventSequence < item.EventSequence)) return false;
            if (impact.Kind == "MINION_SLOW" && (impact.UntilTick <= impact.Tick || consequence.SlowUntilTick != impact.UntilTick)) return false;
            if (impact.Kind == "MINION_CORE_DROP" && (!victim.ObjectiveUnitId.StartsWith("core:", StringComparison.Ordinal) ||
                consequence.ObjectiveState == "OPERATING" && consequence.ObjectiveUnitId == victim.ObjectiveUnitId)) return false;
            if (impact.Kind == "MINION_TOOL_LOSS")
            {
                var inventoryDrop = accepted.FirstOrDefault(e => e.MatchId == item.MatchId && e.EventType == "TEAM_TOOL_LIFECYCLE" &&
                    e.EventSequence > before.Event.EventSequence && e.EventSequence < item.EventSequence &&
                    e.ValueJson["context"]["authorityTick"].ToInt64() == impact.Tick &&
                    e.ValueJson["data"]["action"] == "DROP" &&
                    e.ValueJson["data"]["parentInstanceId"] == victim.HeldToolInstanceId &&
                    e.ValueJson["data"]["instanceId"] == impact.ToolInstanceId &&
                    e.ValueJson["data"]["toolId"].ToInt32() == impact.ToolId &&
                    e.ValueJson["data"]["ownerUserId"] == impact.UserId.ToString("D"));
                if (inventoryDrop == null) return false;
                var tool = after.World.Tools.SingleOrDefault(x => x.InstanceId == impact.ToolInstanceId && x.ToolId == impact.ToolId);
                if (tool == null || tool.Location != "World" || tool.OwnerUserId != null) return false;
                var transitions = accepted.Where(e => e.MatchId == item.MatchId && e.EventType == "AED_V02_TOOL_CARRIER" &&
                    e.EventSequence > inventoryDrop.EventSequence && e.EventSequence < after.Event.EventSequence &&
                    e.ValueJson["data"]["carrier"]["ToolInstanceId"] == impact.ToolInstanceId).OrderBy(e => e.EventSequence).ToArray();
                bool Matches(TelemetryEventDocument e, string action, long fromTick, long toTick)
                {
                    var carrier = e.ValueJson["data"]["carrier"];
                    long tick = carrier["Tick"].ToInt64();
                    return e.SchemaVersion == "1.3" && e.ValueJson["context"]["phase"] == latest.PhaseName &&
                        tick == e.ValueJson["context"]["authorityTick"].ToInt64() && tick >= fromTick && tick <= toTick &&
                        carrier["MinionNetworkId"] == impact.EntityId && carrier["Action"] == action;
                }
                if (transitions.Length == 0 || transitions[0].EventSequence >= item.EventSequence ||
                    !Matches(transitions[0], "STEAL", impact.Tick, impact.Tick)) return false;
                bool stillCarried = transitions.Length == 1 && tool.CarrierMinionId == impact.EntityId;
                // A short carry can end before the next world sample, but the authoritative DROP must complete the same handoff.
                bool releasedBetweenSamples = transitions.Length == 2 && transitions[1].EventSequence > item.EventSequence &&
                    Matches(transitions[1], "DROP", impact.Tick, after.World.Tick) && tool.CarrierMinionId.Length == 0;
                if (!stillCarried && !releasedBetweenSamples) return false;
            }
            if (!impacts.TryAdd(item.Id, impact)) return false;
        }
        if (frames.All(x => x.Sample.OpportunityContractVersion == AEDV02PilotOpportunities.Version))
            for (int i = 1; i < frames.Count; i++)
                foreach (var player in frames[i].Sample.Players)
                {
                    var previous = frames[i - 1].Sample.Players.Single(x => x.UserId == player.UserId);
                    var interval = impacts.Values.Where(x => x.UserId == player.UserId && x.Tick >= frames[i - 1].Sample.Tick && x.Tick <= frames[i].Sample.Tick).ToArray();
                    if (player.SlowUntilTick > frames[i].Sample.Tick && player.SlowUntilTick > previous.SlowUntilTick &&
                        !interval.Any(x => x.Kind == "MINION_SLOW" && x.UntilTick == player.SlowUntilTick)) return false;
                    if (previous.LifeState == "ALIVE" && player.LifeState == "DOWNED" &&
                        !interval.Any(x => x.Kind == "STALKER_DOWN")) return false;
                    if (previous.HeldToolInstanceId.Length != 0 && frames[i].Sample.Tools.Any(x => x.InstanceId == previous.HeldToolInstanceId && x.CarrierMinionId.Length != 0) &&
                        !interval.Any(x => x.Kind == "MINION_TOOL_LOSS" && x.ToolInstanceId == previous.HeldToolInstanceId)) return false;
                }
        var verifiedImpacts = impacts;
        return referenced.All(x => Guid.TryParse(x, out var id) && verifiedImpacts.ContainsKey(id));
    }

    internal static AEDV02ResolvedOpportunity[] ResolveOpportunities(IReadOnlyList<TelemetryEventDocument> accepted,
        List<(TelemetryEventDocument Event, AEDV02WorldSample Sample)> frames, AEDV02SceneManifest? manifest = null,
        string? relevantAxis = null, bool verifyDefensiveCounterplay = true)
    {
        if (frames.Count < 2 || !TryReadImpacts(accepted, frames, out var impacts)) return [];
        var toolOutcomes = new List<AEDV02ResolvedOpportunity>();
        if (manifest != null)
        {
            if (!TryResolveVerifiedResourceManagementOpportunities(accepted, frames, manifest, impacts, out var resourceOutcomes) ||
                !TryResolveNoiseMakerOpportunities(accepted, frames, manifest, out var noiseOutcomes) ||
                !TryResolveStabilizerOpportunities(accepted, frames, manifest, out var stabilizerOutcomes, out _) ||
                !TryResolveVerifiedJammerOpportunities(accepted, frames, manifest, impacts, out var jammerOutcomes) ||
                !TryResolveScannerOpportunities(accepted, frames, manifest, out var scannerOutcomes))
                return [];
            toolOutcomes.AddRange(resourceOutcomes.Concat(noiseOutcomes).Concat(stabilizerOutcomes)
                .Concat(jammerOutcomes).Concat(scannerOutcomes));
        }
        return ResolveVerifiedOpportunities(accepted, frames, manifest, impacts, toolOutcomes, relevantAxis, verifyDefensiveCounterplay);
    }

    private static AEDV02ResolvedOpportunity[] ResolveVerifiedOpportunities(IReadOnlyList<TelemetryEventDocument> accepted,
        List<(TelemetryEventDocument Event, AEDV02WorldSample Sample)> frames, AEDV02SceneManifest? manifest,
        IReadOnlyDictionary<Guid, AEDV02CausalImpact> impacts, IEnumerable<AEDV02ResolvedOpportunity> toolOutcomes,
        string? relevantAxis = null, bool verifyDefensiveCounterplay = true)
    {
        var results = toolOutcomes.ToList();
        var samples = frames.Select(x => x.Sample).ToArray();
        int rate = samples[^1].TickRate;
        foreach (bool minion in new[] { false, true })
        {
            var episodes = samples.SelectMany(s => (minion ? s.Minions : s.Stalkers)
                .Where(x => x.TargetUserId.HasValue && x.EpisodeId.Length != 0 &&
                    (x.State is "CHASE" or "ATTACK" or "HARASS" || verifyDefensiveCounterplay && minion && x.State == "TRACK"))
                .Select(x => (Sample: s, Threat: x))).GroupBy(x => (x.Threat.NetworkId, x.Threat.EpisodeId, User: x.Threat.TargetUserId!.Value));
            foreach (var episode in episodes)
            {
                string id = (minion ? "Minion:" : "Stalker:") + episode.Key.NetworkId + ":" + episode.Key.EpisodeId;
                var user = episode.Key.User;
                if (verifyDefensiveCounterplay && minion)
                {
                    long pursuitStart = episode.First().Sample.Tick;
                    var before = samples.LastOrDefault(s => s.Tick < pursuitStart);
                    var death = samples.FirstOrDefault(s => s.Tick > episode.Last().Sample.Tick);
                    if (before != null && before.Minions.Any(x => x.NetworkId == episode.Key.NetworkId && x.State != "DYING" &&
                            (x.TargetUserId != user || x.State is "IDLE" or "FLEE")) &&
                        death != null && death.Minions.Any(x => x.NetworkId == episode.Key.NetworkId && x.State == "DYING") &&
                        !impacts.Values.Any(x => x.EntityId == episode.Key.NetworkId && x.UserId == user &&
                            x.Tick >= pursuitStart && x.Tick <= death.Tick && x.Kind is "MINION_SLOW" or "MINION_CORE_DROP" or "MINION_TOOL_LOSS") &&
                        VerifiedDefenseRecovery(samples, accepted, user, pursuitStart, death.Tick, rate,
                            s => s.Minions.All(x => x.NetworkId != episode.Key.NetworkId || x.State == "DYING")) is { } recovered)
                    {
                        results.Add(new AEDV02ResolvedOpportunity { Id = id, UserId = user, Axis = "Minion",
                            StartTick = pursuitStart, EndTick = recovered, Resolution = "Success" });
                        continue;
                    }
                }
                var exposed = episode.Where(x => !minion || x.Threat.State != "TRACK").ToArray();
                if (exposed.Length == 0) continue;
                long start = exposed[0].Sample.Tick, end = exposed[^1].Sample.Tick;
                double exposure = exposed.Sum(x => samples.FirstOrDefault(s => s.Tick > x.Sample.Tick) is { } next
                    ? (next.Tick - x.Sample.Tick) / (double)rate : 0);
                if (exposure < AEDV02PilotOpportunities.MinimumExposureSeconds) continue;
                var down = accepted.FirstOrDefault(x => x.EventType == "PLAYER_DOWNED" && x.UserId == episode.Key.User &&
                    x.ValueJson["context"]["authorityTick"].ToInt64() >= start && x.ValueJson["context"]["authorityTick"].ToInt64() <= end + rate &&
                    (!minion && impacts.Values.Any(impact => impact.Kind == "STALKER_DOWN" && impact.EntityId == episode.Key.NetworkId &&
                        impact.UserId == episode.Key.User && impact.Tick == x.ValueJson["context"]["authorityTick"].ToInt64())));
                var minionImpact = minion ? impacts.Values.Where(x => x.EntityId == episode.Key.NetworkId && x.UserId == episode.Key.User &&
                    x.Tick >= start && x.Tick <= end + rate && x.Kind is "MINION_SLOW" or "MINION_CORE_DROP" or "MINION_TOOL_LOSS")
                    .OrderBy(x => x.Tick).FirstOrDefault() : null;
                int beforeOnset = Array.FindLastIndex(samples, x => x.Tick < start);
                // TRACK is part of this Minion's pursuit, but only HARASS counts toward exposure.
                if (minionImpact != null)
                    while (beforeOnset >= 0 && samples[beforeOnset].Minions.Any(x => x.NetworkId == episode.Key.NetworkId &&
                        x.TargetUserId == episode.Key.User && x.EpisodeId == episode.Key.EpisodeId && x.State == "TRACK"))
                        beforeOnset--;
                var onset = beforeOnset >= 0 ? samples[beforeOnset] : null;
                bool observedOnset = onset != null && (minion ? onset.Minions : onset.Stalkers).Any(x => x.NetworkId == episode.Key.NetworkId &&
                    (x.TargetUserId != episode.Key.User || x.State is "IDLE" or "FLEE" or "PATROL" or "SEARCH"));
                string doorId = exposed[^1].Threat.DoorBlockerId;
                if (verifyDefensiveCounterplay && !minion && observedOnset && down == null &&
                    doorId.Length != 0 && manifest?.DoorIds.Contains(doorId) == true && exposed.Length >= 2 &&
                    exposed[^2].Threat.DoorBlockerId == doorId && exposed[^2].Sample == samples.LastOrDefault(s => s.Tick < end))
                {
                    var open = exposed.LastOrDefault(x => x.Sample.Doors.Any(d => d.DoorId == doorId && d.State == "OPEN")).Sample;
                    var recovery = samples.FirstOrDefault(s => s.Tick > end);
                    if (open != null && recovery != null && samples.Where(s => s.Tick > open.Tick && s.Tick <= end)
                            .All(s => s.Doors.Any(d => d.DoorId == doorId && d.State == "CLOSED_UNLOCKED")) &&
                        VerifiedDefenseRecovery(samples, accepted, user, start, recovery.Tick, rate,
                            s => s.Stalkers.Any(x => x.NetworkId == episode.Key.NetworkId && x.State is "PATROL" or "SEARCH")) is { } escaped)
                    {
                        results.Add(new AEDV02ResolvedOpportunity { Id = id, UserId = user, Axis = "Stalker",
                            StartTick = start, EndTick = escaped, Resolution = "Success", DoorBlockerId = doorId });
                        continue;
                    }
                }
                var resolved = samples.Where(x => x.Tick > end && x.Tick <= end + rate * AEDV02PilotOpportunities.SafeResolutionSeconds).ToArray();
                bool success = observedOnset && resolved.Length >= 2 && resolved[^1].Tick >= end + rate * AEDV02PilotOpportunities.SafeResolutionSeconds &&
                    resolved.All(s => IsThreatFree(s, episode.Key.User) &&
                        (minion ? s.Minions : s.Stalkers).Any(x => x.NetworkId == episode.Key.NetworkId &&
                            x.State is "IDLE" or "FLEE" or "DYING" or "PATROL" or "SEARCH"));
                results.Add(new AEDV02ResolvedOpportunity { Id = id,
                    UserId = episode.Key.User, Axis = minion ? "Minion" : "Stalker", StartTick = start,
                    EndTick = Math.Max(start + 1, down != null ? down.ValueJson["context"]["authorityTick"].ToInt64() :
                        minionImpact != null ? minionImpact.Tick : success ? resolved[^1].Tick : samples[^1].Tick),
                    Resolution = !observedOnset ? "Censored" : down != null || minionImpact != null ? "Failure" : success ? "Success" : "Censored" });
            }
        }
        var range = accepted.Where(x => x.EventSequence >= frames[0].Event.EventSequence && x.EventSequence <= frames[^1].Event.EventSequence)
            .OrderBy(x => x.EventSequence).ToArray();
        foreach (var pickup in range.Where(x => x.EventType == "CORE_PICKED_UP" && x.UserId.HasValue))
        {
            var core = pickup.ValueJson["data"]["coreId"].AsString;
            var unit = "core:" + core;
            long start = pickup.ValueJson["context"]["authorityTick"].ToInt64();
            var end = range.FirstOrDefault(x => x.EventSequence > pickup.EventSequence && x.UserId == pickup.UserId &&
                x.EventType is "CORE_PLACED" or "CORE_DROPPED" && x.ValueJson["data"]["coreId"] == core);
            long finish = end?.ValueJson["context"]["authorityTick"].ToInt64() ?? samples[^1].Tick;
            var carrying = samples.Where(x => x.Tick >= start && x.Tick < finish &&
                x.Players.Any(p => p.UserId == pickup.UserId && p.ObjectiveUnitId == unit && p.ObjectiveState == "OPERATING")).ToArray();
            double exposure = carrying.Sum(x => samples.FirstOrDefault(s => s.Tick > x.Tick) is { } next
                ? (Math.Min(next.Tick, finish) - x.Tick) / (double)rate : 0);
            if (exposure < AEDV02PilotOpportunities.MinimumExposureSeconds) continue;
            var consequence = impacts.Values.FirstOrDefault(x => x.UserId == pickup.UserId && x.ObjectiveUnitId == unit &&
                x.Tick >= start && x.Tick <= finish && x.Kind is "STALKER_DOWN" or "MINION_CORE_DROP");
            results.Add(new AEDV02ResolvedOpportunity { Id = "Objective:" + core + ":" + pickup.Id, Axis = "Objective", UserId = pickup.UserId!.Value,
                StartTick = start, EndTick = Math.Max(start + 1, finish), Resolution = end?.EventType == "CORE_PLACED" ? "Success" :
                    end != null && consequence != null ? "Failure" : "Censored" });
        }
        foreach (var attempt in samples.SelectMany(s => s.Players.Where(p => p.IsReviving && p.ReviverUserId.HasValue)
            .Select(p => (Sample: s, Victim: p))).GroupBy(x => (Victim: x.Victim.UserId, Helper: x.Victim.ReviverUserId!.Value)))
        {
            // Each actual Down creates one opportunity per helper, regardless of retries or overlapping source windows.
            foreach (var down in accepted.Where(x => x.EventType == "PLAYER_DOWNED" && x.UserId == attempt.Key.Victim &&
                x.EventSequence <= frames[^1].Event.EventSequence))
            {
                long downTick = down.ValueJson["context"]["authorityTick"].ToInt64();
                var resolution = range.FirstOrDefault(x => x.EventSequence > down.EventSequence && x.UserId == attempt.Key.Victim &&
                    x.EventType is "PLAYER_REVIVED" or "PLAYER_ELIMINATED");
                long endTick = resolution?.ValueJson["context"]["authorityTick"].ToInt64() ?? samples[^1].Tick;
                var observed = attempt.Where(x => x.Sample.Tick >= downTick && x.Sample.Tick < endTick &&
                    x.Sample.Players.Any(p => p.UserId == attempt.Key.Helper && p.LifeState == "ALIVE" && !p.IsCaught)).ToArray();
                if (observed.Length < 2 || observed[^1].Sample.Tick - observed[0].Sample.Tick < rate) continue;
                bool success = resolution?.EventType == "PLAYER_REVIVED" &&
                    resolution.ValueJson["data"]["reviverPlayerId"].AsString == attempt.Key.Helper.ToString("D");
                bool failure = resolution?.EventType == "PLAYER_ELIMINATED" && endTick - observed[^1].Sample.Tick <= 2 * rate;
                results.Add(new AEDV02ResolvedOpportunity { Id = "Teamwork:" + down.Id + ":" + attempt.Key.Helper.ToString("D"),
                    Axis = "Teamwork", UserId = attempt.Key.Helper, StartTick = observed[0].Sample.Tick,
                    EndTick = Math.Max(observed[0].Sample.Tick + 1, endTick), Resolution = success ? "Success" : failure ? "Failure" : "Censored" });
                var first = observed[0].Sample;
                var helper = first.Players.Single(x => x.UserId == attempt.Key.Helper);
                var kit = first.Tools.SingleOrDefault(x => x.Location == "Player" && x.OwnerUserId == helper.UserId &&
                    x.ToolId == 3 && x.RemainingCharges != 0 && x.CarrierMinionId.Length == 0);
                var consume = resolution == null ? null : range.LastOrDefault(x => x.EventType == "TEAM_TOOL_LIFECYCLE" &&
                    x.EventSequence > down.EventSequence && x.EventSequence < resolution.EventSequence &&
                    x.ValueJson["data"]["action"] == "CONSUME" && x.ValueJson["data"]["toolId"].ToInt32() == 3 &&
                    x.ValueJson["data"]["instanceId"] == kit?.InstanceId);
                if (kit != null && manifest?.HasReachableGeometry(new[] { helper.X, helper.Y, helper.Z },
                    new[] { observed[0].Victim.X, observed[0].Victim.Y, observed[0].Victim.Z }, first.Doors) == true)
                    results.Add(new AEDV02ResolvedOpportunity { Id = "Tool:3:" + down.Id + ":" + helper.UserId.ToString("D"),
                        Axis = "Tool", ToolId = 3, UserId = helper.UserId, StartTick = observed[0].Sample.Tick,
                        EndTick = Math.Max(observed[0].Sample.Tick + 1, endTick),
                        Resolution = success && consume != null && resolution!.ValueJson["data"].AsBsonDocument.GetValue("usedFirstAidKit", false).ToBoolean()
                            ? "Success" : failure ? "Failure" : "Censored" });
            }
        }
        return results.Where(x => relevantAxis == null || x.Axis == relevantAxis).ToArray();
    }

    // Current relief only: historical opportunity reconstruction and fingerprints retain their contract.
    internal static AEDV02ResolvedOpportunity[] RevivedStalkerDowns(
        IReadOnlyList<TelemetryEventDocument> accepted, IReadOnlyDictionary<Guid, AEDV02CausalImpact> impacts,
        AEDV02WorldSample latest) => impacts.Where(x => x.Value.Kind == "STALKER_DOWN" &&
            latest.Players.Any(p => p.UserId == x.Value.UserId && p.LifeState == "ALIVE") &&
            accepted.Where(e => (e.UserId == x.Value.UserId && e.EventType is "PLAYER_REVIVED" or "PLAYER_ELIMINATED" ||
                e.EventType == "AED_V02_CAPTURE_EXCLUDED" && e.ValueJson["data"].AsBsonDocument.TryGetValue("debugReviveUserId", out var user) &&
                user == x.Value.UserId.ToString("D")) && e.ValueJson["context"]["authorityTick"].ToInt64() > x.Value.Tick &&
                e.ValueJson["context"]["authorityTick"].ToInt64() <= latest.Tick)
                .OrderBy(e => e.EventSequence).FirstOrDefault()?.EventType == "PLAYER_REVIVED")
        .Select(x => new AEDV02ResolvedOpportunity { Id = "StalkerDown:" + x.Key.ToString("D"),
            UserId = x.Value.UserId, Axis = "Stalker", Resolution = "Failure",
            StartTick = Math.Max(0, x.Value.Tick - 1), EndTick = x.Value.Tick }).ToArray();

    internal static string[] SevereEpisodeIds(IEnumerable<AEDV02ResolvedOpportunity>? opportunities, AEDV02Key key) =>
        opportunities?.Where(x => AEDV02PilotOpportunities.IsSevereFailure(x) &&
                (x.Axis == AEDV02PilotOpportunities.ReliefAxis(key) ||
                 x.Axis == "Objective" && AEDV02PilotOpportunities.ReliefAxis(key) is "Stalker" or "Minion"))
            .Select(x => x.Id).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray() ?? [];

    private static bool IsThreatFree(AEDV02WorldSample sample, Guid user)
    {
        var player = sample.Players.Single(x => x.UserId == user);
        return player.LifeState == "ALIVE" && !player.IsCaught && player.SlowUntilTick <= sample.Tick &&
            !sample.Stalkers.Any(x => x.TargetUserId == user && x.State is "DETECTION" or "CHASE" or "ATTACK" or "SPECIAL") &&
            !sample.Minions.Any(x => x.TargetUserId == user && x.State is "TRACK" or "HARASS");
    }

    private static long? VerifiedDefenseRecovery(AEDV02WorldSample[] samples, IReadOnlyList<TelemetryEventDocument> accepted,
        Guid user, long start, long defenseTick, int rate, Func<AEDV02WorldSample, bool> counterStillEffective)
    {
        long safeUntil = defenseTick + rate * (long)AEDV02PilotOpportunities.SafeResolutionSeconds;
        foreach (var sample in samples.Where(x => x.Tick >= defenseTick))
        {
            if (!IsThreatFree(sample, user) || !counterStillEffective(sample)) return null;
            if (sample.Tick >= safeUntil)
                return accepted.Any(e => e.UserId == user && e.EventType == "PLAYER_DOWNED" &&
                    e.ValueJson["context"]["authorityTick"].ToInt64() >= start &&
                    e.ValueJson["context"]["authorityTick"].ToInt64() <= sample.Tick) ? null : sample.Tick;
        }
        return null;
    }
}
