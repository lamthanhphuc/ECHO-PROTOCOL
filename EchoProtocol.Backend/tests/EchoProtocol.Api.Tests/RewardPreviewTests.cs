using EchoProtocol.Api.Services;
using Xunit;

namespace EchoProtocol.Api.Tests;

public class RewardPreviewTests
{
    private static RewardPreviewRequest Example => new(new() { PolicyKey = "REWARD_V3" },
        "SciFi", "HARD", "WIN", "STANDARD", 1200, 90, 1m, 4, 2, 1, true, false);

    [Theory]
    [InlineData("STANDARD", "ELIGIBLE_V1", 368)]
    [InlineData("DEMO", "DEMO_REWARDED_V1", 368)]
    [InlineData("DEBUG", "DEBUG_ASSISTED_V1", 0)]
    [InlineData("PRACTICE", "PRACTICE_V1", 0)]
    [InlineData("QA", "QA_V1", 0)]
    public void EligibilityUsesTheMatchRules(string mode, string expected, int credits)
    {
        var result = RewardPreview.Calculate(Example with { Mode = mode });
        Assert.NotNull(result);
        Assert.Equal(expected, result.Eligibility);
        Assert.Equal(credits, result.Credits);
        if (credits == 0) Assert.Equal(0, result.Experience);
    }

    [Fact]
    public void V3UsesParticipationForLossAndDisconnectAndV2UsesMatchDuration()
    {
        var loss = Example with { Outcome = "LOSE" };
        var preview = RewardPreview.Calculate(loss);
        Assert.NotNull(preview);
        Assert.Equal(1.5m, preview.CreditedMinutes);
        Assert.Equal(6, preview.Credits);
        Assert.Equal(3, preview.Experience);
        Assert.Equal(preview, RewardPreview.Calculate(Example with { Disconnected = true }));
        Assert.Equal(40, RewardPreview.Calculate(loss with { Settings = new() { PolicyKey = "REWARD_V2" } })?.Credits);
        Assert.Equal(7, RewardPreview.Calculate(Example with { Disconnected = true,
            Settings = new() { PolicyKey = "REWARD_V1", Disconnected = 7 } })?.Credits);
        Assert.Equal(0, RewardPreview.Calculate(Example with { ObjectiveActions = 0, RescueActions = 0 })?.Credits);
    }
}
