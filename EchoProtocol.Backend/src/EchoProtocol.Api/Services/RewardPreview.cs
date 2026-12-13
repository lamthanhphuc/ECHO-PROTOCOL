using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using EchoProtocol.Api.Entities;
using EchoProtocol.Api.Enums;
using EchoProtocol.Api.Services.Interfaces;

namespace EchoProtocol.Api.Services;

public sealed record RewardPreviewRequest(
    [Required] RewardConfiguration Settings,
    [Required] string MapId, [Required] string Difficulty, [Required] string Outcome, [Required] string Mode,
    [Range(1, 86400)] int DurationSeconds, [Range(0, 86400)] [property: JsonRequired] int ParticipationSeconds,
    [Range(typeof(decimal), "0", "1")] [property: JsonRequired] decimal ObjectiveCompletion,
    [Range(0, 10000)] [property: JsonRequired] int ObjectiveActions, [Range(0, 10000)] [property: JsonRequired] int RescueActions,
    [Range(0, 10000)] [property: JsonRequired] int ObjectiveContribution,
    [property: JsonRequired] bool Survived, [property: JsonRequired] bool Disconnected);

public sealed record RewardPreviewResult(string PolicyKey, string Eligibility, int Credits, long Experience,
    decimal? Multiplier, decimal? CreditedMinutes);

// No persistence dependencies. Synthetic identifiers exist only to satisfy snapshot invariants.
public static class RewardPreview
{
    public static RewardPreviewResult? Calculate(RewardPreviewRequest input)
    {
        if (input.MapId is not ("SciFi" or "Scene_A" or "Scene_B") ||
            input.Difficulty is not ("EASY" or "NORMAL" or "HARD") ||
            input.Outcome is not ("WIN" or "LOSE") || input.ParticipationSeconds > input.DurationSeconds ||
            input.Mode is not ("STANDARD" or "DEMO" or "DEBUG" or "PRACTICE" or "QA"))
            return null;

        var settings = input.Settings;
        IRewardPolicy reward;
        IProgressionPolicy progression;
        switch (settings.PolicyKey)
        {
            case RewardPolicyV1.PolicyVersion:
                reward = new RewardPolicyV1(settings);
                progression = new ProgressionPolicyV1();
                break;
            case RewardPolicyV2.PolicyVersion when settings.HasValidV2Settings():
                reward = new RewardPolicyV2(settings);
                progression = new ProgressionPolicyV2(settings);
                break;
            case RewardPolicyV3.PolicyVersion when settings.HasValidV3Settings():
                reward = new RewardPolicyV3(settings);
                progression = new ProgressionPolicyV3(settings);
                break;
            default:
                return null;
        }

        var binding = new MatchAuthorityBinding
        {
            MapId = input.MapId, MatchDataPolicy = RemoteFixedBalanceContract.Standard,
            MatchPurpose = input.Mode is "PRACTICE" or "QA" ? input.Mode : MatchEligibility.Production,
            RewardConfigurationJson = "{}"
        };
        if (input.Mode == "DEMO") MatchEligibility.AllowDemoRewards(binding);
        var eligibility = MatchEligibility.ForResult(binding, input.Mode is "DEMO" or "DEBUG");
        if (!MatchEligibility.ReceivesRewards(eligibility))
            return new(settings.PolicyKey, eligibility, 0, 0, null, null);

        var player = new RewardPlayerSnapshot(Guid.NewGuid(), input.Survived, input.Disconnected,
            0, 0, 0, input.ObjectiveContribution, input.ObjectiveActions, input.RescueActions, true, input.ParticipationSeconds);
        var match = new RewardMatchSnapshot(Guid.NewGuid(), input.Outcome == "WIN" ? MatchOutcome.WIN : MatchOutcome.LOSE,
            input.ObjectiveCompletion, input.DurationSeconds, [player], input.MapId, input.Difficulty);
        var v3 = reward as RewardPolicyV3;
        return new(settings.PolicyKey, eligibility, reward.Calculate(match).Single().CurrencyAmount,
            progression.Calculate(match).Single().ExperiencePoints, v3?.Multiplier(match),
            input.Outcome == "LOSE" || input.Disconnected ? v3?.CreditedMinutes(match, player) : null);
    }
}
