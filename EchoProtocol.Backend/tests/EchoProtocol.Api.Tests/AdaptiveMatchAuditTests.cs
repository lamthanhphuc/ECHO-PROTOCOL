using System.Text.Json;
using EchoProtocol.Api.Configurations;
using Microsoft.Extensions.Options;
using System.Reflection;
using EchoProtocol.Api.DTOs.Scenarios;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace EchoProtocol.Api.Tests;

public sealed class AdaptiveMatchAuditTests
{
    [Fact]
    public void PartialResourceEvidence_IsReportedAsLowerBoundAndNeverAsUnknownZeroOrTier()
    {
        var user = Guid.NewGuid();
        var source = JsonSerializer.Deserialize<AEDV02SourceResult>(JsonSerializer.Serialize(new
        {
            Fingerprint = "verified-source", PhaseOrdinal = 1, PressureComplete = false,
            MissingChannels = new[] { "ResourceAccess" },
            PlayerPressure = new Dictionary<Guid, double> { [user] = .42 },
            PressureComponents = new Dictionary<Guid, double[]> { [user] = new[] { .5, .2, .1, 0d, .3 } }
        }), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        var result = Build(source, null, null);
        var player = Assert.Single(Property<object[]>(result, "Players"));

        Assert.Equal("VERIFIED_PARTIAL", Property<string>(result, "PressureStatus"));
        Assert.Equal(new[] { "ResourceAccess" }, Property<string[]>(result, "MissingChannels"));
        Assert.Equal("UNAVAILABLE_COMPLETE_PRESSURE_REQUIRED", Property<string>(result, "CompleteTierStatus"));
        Assert.Null(Property<double?>(player, "VerifiedScore"));
        Assert.Equal(.42, Property<double?>(player, "ConservativeLowerBound"));
        Assert.Null(Property<int?>(player, "Tier"));
        Assert.Equal("UNAVAILABLE_COMPLETE_PRESSURE_REQUIRED", Property<string>(player, "TierStatus"));
        var components = Property<object[]>(player, "Components");
        Assert.Null(Property<double?>(Assert.Single(components, x => Property<string>(x, "Channel") == "Resource"), "Value"));
        Assert.Equal(.5, Property<double?>(Assert.Single(components, x => Property<string>(x, "Channel") == "Stalker"), "Value"));
    }

    [Fact]
    public void IncompleteObservation_DoesNotClaimAConservativeLowerBound()
    {
        var user = Guid.NewGuid();
        var source = JsonSerializer.Deserialize<AEDV02SourceResult>(JsonSerializer.Serialize(new
        {
            PressureComplete = false, MissingChannels = new[] { "MinimumObservation" },
            PlayerPressure = new Dictionary<Guid, double> { [user] = .31 },
            PressureComponents = new Dictionary<Guid, double[]> { [user] = new[] { .2, .1, 0d, 0d, .3 } }
        }), new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        var player = Assert.Single(Property<object[]>(Build(source, null, null), "Players"));
        Assert.Null(Property<double?>(player, "VerifiedScore"));
        Assert.Null(Property<double?>(player, "ConservativeLowerBound"));
        Assert.Null(Property<int?>(player, "Tier"));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("ChaseSpeed", false)]
    [InlineData("SupportTool", true)]
    public void RuntimePlanListsAllTwelveKeysAndDistinguishesReceiptFromVerifiedGameplay(string changedKey, bool gameplayVerified)
    {
        var row = new AEDV02Decision { ApprovalStatus = "APPROVED", ApplyStatus = "PENDING", PlanRevision = 4, ChangedKey = changedKey };
        var values = Enumerable.Range(0, 12).Select(x => (double)x).ToArray();

        var result = Build(null, row, values, hostApplied: false);
        var plan = Property<object>(result, "RuntimePlan");

        Assert.Equal(12, Property<System.Collections.IDictionary>(plan, "Values").Count);
        Assert.False(Property<bool>(plan, "BehaviorallyVerified"));
        Assert.False(Property<bool>(plan, "HostApplied"));
        Assert.False(IsVerifiedReceipt(row));
        var support = Property<object>(result, "Support");
        Assert.Equal(2, Property<int>(support, "OrdinaryActions"));
        Assert.Equal(1, Property<int>(support, "EmergencyActions"));
        row.ApplyStatus = "APPLIED";
        row.ReceiptId = Guid.NewGuid(); row.EffectEventId = Guid.NewGuid(); row.AppliedTick = 10; row.AppliedAtUtc = DateTime.UtcNow;
        Assert.True(IsVerifiedReceipt(row));
        var verified = Property<object>(Build(null, row, values, hostApplied: true), "RuntimePlan");
        Assert.True(Property<bool>(verified, "HostApplied"));
        Assert.Equal(gameplayVerified, Property<bool>(verified, "BehaviorallyVerified"));
    }

    [Fact]
    public void MissingPlanReportsAllTwelveKeysAsUnknown()
    {
        var plan = Property<object>(Build(null, null, null), "RuntimePlan");
        var values = Property<System.Collections.IDictionary>(plan, "Values");
        Assert.Equal(12, values.Count);
        Assert.All(values.Values.Cast<object?>(), Assert.Null);
        Assert.Null(Property<int?>(plan, "Revision"));
    }

    private static object Build(AEDV02SourceResult? source, AEDV02Decision? row, double[]? values, bool hostApplied = false)
    {
        var support = typeof(AdaptiveMatchAuditService).Assembly.GetType("EchoProtocol.Api.Services.AdaptiveSupportEvidence", true)!;
        var supportValue = Activator.CreateInstance(support, 2, 1)!;
        return typeof(AdaptiveMatchAuditService).GetMethod("BuildEvidenceDiagnostics", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, new object?[] { source, row, values, supportValue, hostApplied })!;
    }

    private static bool IsVerifiedReceipt(AEDV02Decision row) => (bool)typeof(AdaptiveMatchAuditService)
        .GetMethod("IsVerifiedReceipt", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, new object[] { row })!;

    private static T Property<T>(object target, string name) => (T)target.GetType().GetProperty(name)!.GetValue(target)!;
}

public sealed partial class ScenarioServiceTests
{
    [Theory]
    [InlineData("ABORTED")]
    [InlineData("PENDING")]
    public async Task AdaptiveMatchAudit_UsesCommittedPlanWhenNewerApprovalWasNotApplied(string state)
    {
        await using var f = await ValidV02Fixture();
        var baseline = AEDV02Plan.Normal();
        var proposed = baseline.With(AEDV02Key.DetectionAcquireSeconds, 1.5);
        f.Db.AEDV02Decisions.AddRange(
            new AEDV02Decision
            {
                DecisionId = Guid.NewGuid(), MatchId = f.MatchId, PhaseOrdinal = 0, DecisionPoint = "PRE_MATCH",
                PlanRevision = 1, PlanFingerprint = baseline.Fingerprint(), PlanValuesJson = JsonSerializer.Serialize(baseline.ToArray()),
                ApprovalStatus = "APPROVED", ApplyStatus = "APPLIED", ReceiptId = Guid.NewGuid(), EffectEventId = Guid.NewGuid(),
                AppliedTick = 1, AppliedAtUtc = Now
            },
            new AEDV02Decision
            {
                DecisionId = Guid.NewGuid(), MatchId = f.MatchId, PhaseOrdinal = 1, DecisionPoint = "SAFE_WINDOW", WindowSequence = 1,
                ExpectedPlanRevision = 1, PlanRevision = 2, PlanFingerprint = proposed.Fingerprint(),
                PlanValuesJson = JsonSerializer.Serialize(proposed.ToArray()), ApprovalStatus = "APPROVED", ApplyStatus = state
            });
        await f.Db.SaveChangesAsync();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var audit = await new AdaptiveMatchAuditService(f.Db, new AcceptedEvidenceRepository([]),
            NullLogger<AdaptiveMatchAuditService>.Instance, cache, new ProfileTuningService(f.Db,
                Options.Create(new PlayerAIProfileSettings()), Options.Create(new TeamProfileSettings()), TimeProvider.System)).GetAsync(f.MatchId, default);

        Assert.True(audit.IsSuccess, audit.Message);
        var runtime = JsonSerializer.SerializeToElement(audit.Data, new JsonSerializerOptions(JsonSerializerDefaults.Web))
            .GetProperty("evidence").GetProperty("runtimePlan");
        Assert.Equal(1, runtime.GetProperty("revision").GetInt32());
        Assert.True(runtime.GetProperty("hostApplied").GetBoolean());
        Assert.Equal(1.25, runtime.GetProperty("values").GetProperty("DetectionAcquireSeconds").GetDouble());
    }
}
