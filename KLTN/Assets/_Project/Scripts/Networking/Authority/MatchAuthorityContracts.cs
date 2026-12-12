using System;

namespace EchoProtocol.Networking.Authority
{
    [Serializable]
    public sealed class CreateMatchAuthorityRequest
    {
        public string fusionSessionName;
        public int maxPlayers;
    }

    [Serializable]
    public sealed class MatchAuthorityDto
    {
        public MatchRosterPlayerDto[] players;
        public string matchId;
        public string fusionSessionName;
        public string hostUserId;
        public int maxPlayers;
        public string status;
        public string leaseExpiresAtUtc;
        public string mapId;
        public string difficulty;
        public string resolutionMode;
        public string balanceSource;
        public string balanceProtocolVersion;
        public string balanceBuildVersion;
        public string balanceVersion;
        public string balanceHash;
        public string matchDataPolicy;
        public string rewardPolicyVersion;
    }

    [Serializable]
    public sealed class MatchRosterPlayerDto
    {
        public string userId;
        public bool disconnected;
        public bool kicked;
    }

    [Serializable]
    public sealed class KickDecisionDto
    {
        public string actionId;
        public string userId;
        public string reason;
        public string hostExecutedAtUtc;
    }

    [Serializable]
    public sealed class RoomSessionDto
    {
        public string roomInstanceId;
        public string currentMatchId;
        public bool matchPublished;
    }

    [Serializable]
    public sealed class CreateRoomSessionRequest
    {
        public string requestId;
        public string fusionSessionName;
        public string region;
    }

    [Serializable]
    public sealed class PrepareRoomMatchRequest
    {
        public string requestId;
        public int maxPlayers;
    }

    [Serializable]
    public sealed class ActivateRoomRequest
    {
        public string actualRegion;
    }

    [Serializable]
    public sealed class IssueJoinProofRequest
    {
        public int fusionActorNumber;
        public string fusionSessionName;
    }

    [Serializable]
    public sealed class JoinProofDto
    {
        public string proof;
        public string expiresAtUtc;
    }

    [Serializable]
    public sealed class BindMatchPlayerRequest
    {
        public int fusionActorNumber;
        public string joinProof;
    }

    [Serializable]
    public sealed class MatchPlayerBindingDto
    {
        public string userId;
        public int fusionActorNumber;
        public string boundAtUtc;
    }

    [Serializable]
    public sealed class TakeoverMatchAuthorityRequest
    {
        public string fusionSessionName;
        public int fusionActorNumber;
    }

    [Serializable]
    public sealed class MatchPlayerEntitlementsDto
    {
        public string userId;
        public string[] shopItemIds = Array.Empty<string>();
    }

    [Serializable]
    public sealed class EndMatchAuthorityRequest
    {
        public string reason;
    }

    [Serializable]
    public sealed class StartMatchAuthorityRequest
    {
        public bool practice;
        public bool supportsRewardIntegrity;
        public string mapId;
        public string difficulty;
        public bool supportsSalvageDaily;
        public bool supportsSalvageRunRules;
    }

    [Serializable]
    public sealed class StartMatchV2Request
    {
        public bool practice;
        public bool supportsRewardIntegrity;
        public bool prepareBalance;
        public bool supportsRelativeAdaptiveV02;
        public string gameVersion;
        public bool supportsGameplayTuning;
        public bool supportsStandardRfb2;
        public string mapId;
        public string difficulty;
        public string resolutionMode;
        public string balanceSource;
        public string balanceProtocolVersion;
    }

    [Serializable]
    public sealed class LockedBalanceDto
    {
        public string matchId;
        public string balanceVersion;
        public string balanceHash;
        public string balanceProtocolVersion;
        public string snapshotPayloadBase64;
    }

    [Serializable]
    public sealed class SubmitMatchResultRequestDto
    {
        public bool usedDebugCheats;
        public bool debugMarkerRecorded;
        public bool salvageEvidence;
        public bool salvageRunFailed;
        public int salvageCompletedLevels,salvageCompletedDays;
        public int evidenceVersion = 2;
        public string outcome;
        public float objectiveCompletion;
        public SubmitMatchResultPlayerDto[] players = Array.Empty<SubmitMatchResultPlayerDto>();
    }

    [Serializable]
    public sealed class SalvageSubmitMatchResultRequestDto
    {
        public bool usedDebugCheats;
        public int evidenceVersion,salvageCompletedLevels,salvageCompletedDays;
        public bool salvageRunFailed;
        public string outcome;
        public float objectiveCompletion;
        public SubmitMatchResultPlayerDto[] players;
    }
    [Serializable]
    public sealed class DebugSubmitMatchResultRequestDto
    {
        public bool usedDebugCheats;
        public int evidenceVersion;
        public string outcome;
        public float objectiveCompletion;
        public SubmitMatchResultPlayerDto[] players;
    }
    // Keep normal result payloads compatible during the backend/client rollout.
    [Serializable]
    public sealed class StandardSubmitMatchResultRequestDto
    {
        public int evidenceVersion;
        public string outcome;
        public float objectiveCompletion;
        public SubmitMatchResultPlayerDto[] players;
    }

    [Serializable]
    public sealed class SubmitMatchResultPlayerDto
    {
        public int objectiveActions;
        public int rescueActions;
        public bool evidenceComplete;
        public string userId;
        public bool survived;
        public bool disconnected;
        public int detectionCount;
        public int downedCount;
        public int reviveCount;
        public int objectiveContribution;
    }

    [Serializable]
    public class LegacySubmitMatchResultRequestDto
    {
        public string outcome;
        public float objectiveCompletion;
        public LegacySubmitMatchResultPlayerDto[] players;
    }

    [Serializable]
    public sealed class MarkedLegacySubmitMatchResultRequestDto : LegacySubmitMatchResultRequestDto
    {
        public bool usedDebugCheats;
    }

    [Serializable]
    public sealed class LegacySubmitMatchResultPlayerDto
    {
        public string userId;
        public bool survived;
        public bool disconnected;
        public int detectionCount;
        public int downedCount;
        public int reviveCount;
        public int objectiveContribution;
    }

    [Serializable]
    public sealed class MatchResultResponseDto
    {
        public string matchId;
        public string outcome;
        public int durationSeconds;
        public float objectiveCompletion;
        public int playerCount;
        public string rewardStatus;
        public bool isReplay;
    }

    [Serializable]
    public sealed class RewardMeResponseDto
    {
        public string eligibility;
        public string matchId;
        public string rewardStatus;
        public int currencyAmount;
        public int balanceBefore;
        public int balanceAfter;
        public long experiencePointsAwarded;
        public long currentExperiencePoints;
        public int currentLevel;
        public int levelBefore;
        public int levelAfter;
        public EchoProtocol.Profile.LevelUnlockDto[] unlockedItems;
        public EchoProtocol.Profile.ProgressionCosmeticDto[] cosmeticRewards;
        public string policyVersion;
        public string progressionPolicyVersion;
        public string processedAtUtc;
    }

    [Serializable]
    public sealed class DisconnectMatchPlayerRequest
    {
        public string expectedUserId;
    }

    [Serializable]
    public sealed class EmptyMatchAuthorityRequest { }
}
