using EchoProtocol.AI.Common.AED;
using EchoProtocol.Api.DTOs.Scenarios;
using EchoProtocol.Api.Services;
using System.Reflection;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class AEDV02CauseDrivenSelectionTests
{
    [Fact]
    public void MissingOrIncompleteEpisodesNeitherAttributeNorBlockRelief()
    {
        var user = Guid.NewGuid();
        AEDV02ResolvedOpportunity[]?[] inputs = [null, [], [new() { UserId = user }]];
        foreach (var input in inputs)
        {
            Assert.Null(AEDV02PilotPolicy.AttributableReliefEpisode(AEDV02Key.ChaseSpeed, input));
            Assert.True(AEDV02PilotPolicy.ReliefEvidenceAvailable(input, AEDV02Key.ChaseSpeed, user));
        }
    }

    [Fact]
    public void AttributionConsumesOneDownAndItsAliasButPreservesDistinctAndIndependentCauses()
    {
        var user = Guid.NewGuid();
        var first = new AEDV02ResolvedOpportunity { Id = "StalkerDown:first", UserId = user, Axis = "Stalker", Resolution = "Failure", StartTick = 9, EndTick = 10 };
        var alias = new AEDV02ResolvedOpportunity { Id = "Stalker:net:episode", UserId = user, Axis = "Stalker", Resolution = "Failure", StartTick = 1, EndTick = 10 };
        var second = new AEDV02ResolvedOpportunity { Id = "StalkerDown:second", UserId = user, Axis = "Stalker", Resolution = "Failure", StartTick = 19, EndTick = 20 };
        var rows = new[] { first, alias, second };
        Assert.Equal(first.Id, AEDV02PilotPolicy.CanonicalReliefId(alias, rows));
        Assert.Equal(second.Id, AEDV02PilotPolicy.AttributableReliefEpisode(AEDV02Key.ChaseSpeed, rows)?.Id);
        second.Id = "Consumed:" + second.Id; second.Resolution = "Censored";
        Assert.True(AEDV02PilotPolicy.ReliefEvidenceAvailable(rows, AEDV02Key.ChaseSpeed, user));
        Assert.Equal(first.Id, AEDV02PilotPolicy.AttributableReliefEpisode(AEDV02Key.ChaseSpeed, rows)?.Id);
        first.Id = "Consumed:" + first.Id; first.Resolution = "Censored";
        alias.Id = "Consumed:" + alias.Id; alias.Resolution = "Censored";
        Assert.False(AEDV02PilotPolicy.ReliefEvidenceAvailable(rows, AEDV02Key.ChaseSpeed, user));
        Assert.True(AEDV02PilotPolicy.ReliefEvidenceAvailable(rows, AEDV02Key.Zone1MinionCap, user));
        Assert.True(AEDV02PilotPolicy.ReliefEvidenceAvailable(rows, AEDV02Key.ResourceGrade, user));
        var independent = new AEDV02ResolvedOpportunity { Id = "Stalker:new-escape", UserId = user, Axis = "Stalker", Resolution = "Failure", StartTick = 30, EndTick = 40 };
        Assert.True(AEDV02PilotPolicy.ReliefEvidenceAvailable(rows.Append(independent), AEDV02Key.ChaseSpeed, user));
        Assert.True(AEDV02PilotPolicy.ReliefEvidenceAvailable(rows, AEDV02Key.ChaseSpeed, Guid.NewGuid()));
    }

    [Fact]
    public void LegacyIncompletePressureNeedsIndependentVerifiedCauseNotJustRecentDown()
    {
        var user = Guid.NewGuid();
        var source = new AEDV02SourceResult("source", 1, 0, 30, "roster", "scene",
            new() { [user] = .1 }, new() { [user] = [.8, 0, .2, 0, 0] },
            new(), [user], true, 1, 1, "CORE_COLLECTION", 1, AEDV02Plan.Normal().Fingerprint(),
            DateTime.UtcNow, false, ["ResourceNeedOutsideRevive", "ObjectiveThreatInterruption"]);
        var eligibility = typeof(AEDV02DecisionService).GetMethod("HasRelevantReliefEvidence", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.False((bool)eligibility.Invoke(null, [source, AEDV02Key.ChaseSpeed, .65])!);
        var verified = new AEDV02ResolvedOpportunity { Id = "StalkerDown:verified-impact", UserId = user,
            Axis = "Stalker", Resolution = "Failure", StartTick = 10, EndTick = 11 };
        Assert.True((bool)eligibility.Invoke(null, [source with { ResolvedOpportunities = [verified] }, AEDV02Key.ChaseSpeed, .65])!);
        Assert.False((bool)eligibility.Invoke(null, [source with { ResolvedOpportunities = [verified] }, AEDV02Key.Zone1MinionCap, .65])!);
    }

    [Theory]
    [InlineData(6.5, 7.5, 7, true, 6.75)]
    [InlineData(6.5, 7.5, 7.5, true, 7.5)]
    [InlineData(6.5, 7.5, 8, true, 8.25)]
    [InlineData(7, 7.5, 7, false, 7.5)]
    public void RelativeChaseReliefRespectsLockedBaselineAndPatrolFloor(double patrol, double baseline,
        double tier, bool allowed, double expected)
    {
        Assert.Equal(allowed, AEDV02Plan.TryResolveChaseSpeed(patrol, baseline, tier, out var speed));
        Assert.Equal(expected, speed);
    }

    [Theory]
    [InlineData("STALKER_DOWN", true, "ALIVE", 1)]
    [InlineData("STALKER_DOWN", false, "ALIVE", 0)]
    [InlineData("STALKER_DOWN", true, "DOWNED", 0)]
    [InlineData("MINION_SLOW", true, "ALIVE", 0)]
    public void DownReliefRequiresVerifiedStalkerImpactAndCompletedRevival(string kind, bool revived, string life, int expected)
    {
        var user = Guid.NewGuid(); var impactId = Guid.NewGuid();
        var impacts = new Dictionary<Guid, AEDV02CausalImpact> { [impactId] = new() { Kind = kind, UserId = user, Tick = 20 } };
        var events = new List<EchoProtocol.Api.Data.Telemetry.TelemetryEventDocument>();
        if (revived) events.Add(new() { EventType = "PLAYER_REVIVED", UserId = user,
            ValueJson = new MongoDB.Bson.BsonDocument { ["context"] = new MongoDB.Bson.BsonDocument { ["authorityTick"] = 25 } } });
        var latest = new AEDV02WorldSample { Tick = 30, Players = [new() { UserId = user, LifeState = life }] };
        var method = typeof(AEDV02SourceVerifier).GetMethod("RevivedStalkerDowns", BindingFlags.Static | BindingFlags.NonPublic)!;
        var result = (AEDV02ResolvedOpportunity[])method.Invoke(null, [events, impacts, latest])!;
        Assert.Equal(expected, result.Length);
        if (expected == 1) Assert.Equal("StalkerDown:" + impactId.ToString("D"), result[0].Id);
    }

    [Fact]
    public void DownPriorityUsesOnlyVerifiedStalkerConsequencesAndNeverSpecialOnlyFallback()
    {
        var user = Guid.NewGuid();
        var down = new AEDV02ResolvedOpportunity { Id = "StalkerDown:verified-impact", UserId = user,
            Axis = "Stalker", Resolution = "Failure", StartTick = 1, EndTick = 2 };
        var candidates = new Dictionary<AEDV02Key, double> { [AEDV02Key.ChaseSpeed] = 1, [AEDV02Key.SpecialCooldownSeconds] = 1 };
        Assert.Equal(AEDV02Key.ChaseSpeed, AEDV02PilotPolicy.SelectCausalReliefKey(candidates, 5, [down]));
        candidates.Remove(AEDV02Key.ChaseSpeed);
        Assert.Null(AEDV02PilotPolicy.SelectCausalReliefKey(candidates, 5, [down]));
        down.Resolution = "Censored";
        down.Id = "Consumed:" + down.Id;
        Assert.False(AEDV02PilotPolicy.ReliefEvidenceAvailable([down], AEDV02Key.ChaseSpeed, user));
        Assert.False(AEDV02PilotPolicy.IsDownRelief(new AEDV02ResolvedOpportunity { Id = "unrelated", UserId = user,
            Axis = "Minion", Resolution = "Failure", StartTick = 1, EndTick = 2 }));
    }

    [Fact]
    public void DebugSelfReviveCannotTurnAnOldDownIntoReliefAfterALaterTeammateRevive()
    {
        var user = Guid.NewGuid();
        var events = new EchoProtocol.Api.Data.Telemetry.TelemetryEventDocument[] {
            new() { EventType = "AED_V02_CAPTURE_EXCLUDED", EventSequence = 1,
                ValueJson = new MongoDB.Bson.BsonDocument {
                    ["data"] = new MongoDB.Bson.BsonDocument { ["exclusion"] = "DEBUG_GOD_MODE", ["debugReviveUserId"] = user.ToString("D") },
                    ["context"] = new MongoDB.Bson.BsonDocument { ["authorityTick"] = 22 } } },
            new() { EventType = "PLAYER_REVIVED", EventSequence = 2, UserId = user,
                ValueJson = new MongoDB.Bson.BsonDocument { ["context"] = new MongoDB.Bson.BsonDocument { ["authorityTick"] = 25 } } }
        };
        var impact = new AEDV02CausalImpact { Kind = "STALKER_DOWN", UserId = user, Tick = 20 };
        var impacts = new Dictionary<Guid, AEDV02CausalImpact> { [Guid.NewGuid()] = impact };
        var latest = new AEDV02WorldSample { Tick = 30, Players = [new() { UserId = user, LifeState = "ALIVE" }] };
        var method = typeof(AEDV02SourceVerifier).GetMethod("RevivedStalkerDowns", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.Empty((AEDV02ResolvedOpportunity[])method.Invoke(null, [events, impacts, latest])!);
    }

    [Fact]
    public void EveryPlanKeyHasARelevantEvidenceAndValidSingleStepPlanPath()
    {
        var normal = AEDV02Plan.Normal();
        foreach (AEDV02Key key in Enum.GetValues<AEDV02Key>())
        {
            var previous = key switch
            {
                AEDV02Key.Zone1MinionCap => normal.With(key, 1),
                AEDV02Key.Zone2MinionCap => normal.With(key, 2),
                AEDV02Key.Zone3AdaptiveMinionCap => normal.With(key, 1),
                AEDV02Key.CabinetAmbushEnabled => normal.With(key, 1),
                _ => normal
            };
            double current = previous.Get(key);
            Assert.True(AEDV02PilotOpportunities.TryGetReliefTier(key, current, out var next), key.ToString());
            Assert.Contains(next, AEDV02Plan.AllowedValues(key));
            Assert.False(AEDV02Plan.IsAdverse(key, current, next), key.ToString());
            var proposal = previous.With(key, next);
            int initialOptionalBudget = key == AEDV02Key.OptionalToolBudget ? 2 : 0;
            Assert.True(proposal.TryValidateChange(previous, AEDV02DecisionPoint.SAFE_WINDOW, false, initialOptionalBudget,
                out var changed, out _, relative: key == AEDV02Key.Zone3AdaptiveMinionCap), key.ToString());
            Assert.Equal(key, changed);
            Assert.Equal(AEDV02PilotOpportunities.ReliefAxis(key), AEDV02PilotPolicy.ReliefChannel(key) switch
            {
                AEDV02PressureChannel.Stalker => "Stalker",
                AEDV02PressureChannel.Minion => "Minion",
                AEDV02PressureChannel.Resource => "ResourceManagement",
                _ => throw new InvalidOperationException(key.ToString())
            });
            var user = Guid.NewGuid();
            var components = new double[5];
            components[(int)AEDV02PilotPolicy.ReliefChannel(key)] = 1;
            var source = new AEDV02SourceResult("source", 1, 0, 1, "roster", "scene",
                new Dictionary<Guid, double> { [user] = .65 }, new Dictionary<Guid, double[]> { [user] = components },
                new Dictionary<Guid, string>(), [], true, 1, 1, "CORE_COLLECTION", 0, AEDV02Plan.Normal().Fingerprint(),
                DateTime.UtcNow, true, []);
            var eligibility = typeof(AEDV02DecisionService).GetMethod("HasRelevantReliefEvidence", BindingFlags.NonPublic | BindingFlags.Static)!;
            Assert.True((bool)eligibility.Invoke(null, new object[] { source, key, .65 })!, key.ToString());
        }
    }

    [Fact]
    public void EvidenceWinsAndEqualEvidenceSelectionRotatesDeterministically()
    {
        var tied = new Dictionary<AEDV02Key, double>
        { [AEDV02Key.ChaseSpeed] = 1, [AEDV02Key.Zone1MinionCap] = 1 };
        Assert.Equal(AEDV02Key.ChaseSpeed, AEDV02PilotPolicy.SelectReliefKey(tied, 0));
        Assert.Equal(AEDV02Key.ChaseSpeed, AEDV02PilotPolicy.SelectReliefKey(tied, 0));
        Assert.Equal(AEDV02Key.Zone1MinionCap, AEDV02PilotPolicy.SelectReliefKey(tied, 6));
        tied[AEDV02Key.Zone1MinionCap] = 2;
        Assert.Equal(AEDV02Key.Zone1MinionCap, AEDV02PilotPolicy.SelectReliefKey(tied, 0));
    }

    [Fact]
    public void CausalReliefRequiresVerifiedFailureOnRelevantAxis()
    {
        var user = Guid.NewGuid();
        var failure = new AEDV02ResolvedOpportunity
        { Id = "Stalker:1:episode-2", UserId = user, Axis = "Stalker", Resolution = "Failure", StartTick = 1, EndTick = 2 };
        var success = new AEDV02ResolvedOpportunity
        { Id = "Stalker:1:episode-3", UserId = user, Axis = "Stalker", Resolution = "Success", StartTick = 3, EndTick = 4 };
        Assert.True(AEDV02PilotOpportunities.HasCausalRelief(new[] { failure }, AEDV02Key.ChaseSpeed, user));
        Assert.False(AEDV02PilotOpportunities.HasCausalRelief(new[] { success }, AEDV02Key.ChaseSpeed, user));
        Assert.False(AEDV02PilotOpportunities.HasCausalRelief(new[] { failure }, AEDV02Key.Zone1MinionCap, user));
    }

    [Fact]
    public void PartialResourceAccessPressureAllowsOnlyRelevantNonResourceScoreRelief()
    {
        var user = Guid.NewGuid();
        var components = new double[5]; components[(int)AEDV02PressureChannel.Stalker] = .8;
        var source = new AEDV02SourceResult("source", 1, 0, 1, "roster", "scene",
            new Dictionary<Guid, double> { [user] = .8 }, new Dictionary<Guid, double[]> { [user] = components },
            new Dictionary<Guid, string>(), [], true, 1, 1, "CORE_COLLECTION", 0, AEDV02Plan.Normal().Fingerprint(),
            DateTime.UtcNow, false, ["ResourceAccess"], OpportunityContractVersion: AEDV02PilotOpportunities.Version);
        var eligibility = typeof(AEDV02DecisionService).GetMethod("HasRelevantReliefEvidence", BindingFlags.NonPublic | BindingFlags.Static)!;
        Assert.True((bool)eligibility.Invoke(null, new object[] { source, AEDV02Key.ChaseSpeed, .65 })!);
        Assert.False((bool)eligibility.Invoke(null, new object[] { source, AEDV02Key.ResourceGrade, .65 })!);
        var consumed = new AEDV02ResolvedOpportunity { Id = "Consumed:StalkerDown:old", UserId = user,
            Axis = "Stalker", Resolution = "Censored", StartTick = 1, EndTick = 2 };
        var residual = source with { ResolvedOpportunities = [consumed] };
        Assert.False((bool)eligibility.Invoke(null, new object[] { residual, AEDV02Key.ChaseSpeed, .65 })!,
            "Residual high aggregate pressure cannot reuse a consumed causal episode.");
        var distinct = new AEDV02ResolvedOpportunity { Id = "Stalker:new-failure", UserId = user,
            Axis = "Stalker", Resolution = "Failure", StartTick = 3, EndTick = 4 };
        Assert.True((bool)eligibility.Invoke(null, new object[] { residual with { ResolvedOpportunities = [consumed, distinct] }, AEDV02Key.ChaseSpeed, .65 })!);
        Assert.False((bool)eligibility.Invoke(null, new object[] { source with { MissingChannels = ["ResourceAccess", "MinimumObservation"] }, AEDV02Key.ChaseSpeed, .65 })!);
        var invalidComponents = new double[5]; invalidComponents[0] = double.NaN;
        Assert.False((bool)eligibility.Invoke(null, new object[] { source with { PressureComponents = new Dictionary<Guid, double[]> { [user] = invalidComponents } }, AEDV02Key.ChaseSpeed, .65 })!);
    }
}
