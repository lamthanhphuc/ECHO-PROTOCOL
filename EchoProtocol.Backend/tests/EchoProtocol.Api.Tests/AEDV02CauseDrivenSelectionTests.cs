using EchoProtocol.AI.Common.AED;
using EchoProtocol.Api.DTOs.Scenarios;
using EchoProtocol.Api.Services;
using System.Reflection;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class AEDV02CauseDrivenSelectionTests
{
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
        Assert.False((bool)eligibility.Invoke(null, new object[] { source with { MissingChannels = ["ResourceAccess", "MinimumObservation"] }, AEDV02Key.ChaseSpeed, .65 })!);
        var invalidComponents = new double[5]; invalidComponents[0] = double.NaN;
        Assert.False((bool)eligibility.Invoke(null, new object[] { source with { PressureComponents = new Dictionary<Guid, double[]> { [user] = invalidComponents } }, AEDV02Key.ChaseSpeed, .65 })!);
    }
}
