using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EchoProtocol.MatchFlow;
using EchoProtocol.Diagnostics;
using EchoProtocol.Gameplay;
using EchoProtocol.AI.AED;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.AI.Listener.Noise;
using EchoProtocol.Networking.Authority;
using EchoProtocol.RelayA;
using EchoProtocol.RelayB;
using EchoProtocol.TeamTools;
using EchoProtocol.Telemetry;
using EchoProtocol.UI.Result;
using Fusion;
using UnityEngine;

namespace EchoProtocol.Networking
{
    public struct RelayABreakerTelemetry : INetworkStruct
    {
        public uint Red;
        public uint Pulse;
        public int Pattern;
        public int Moves;
        public int Sequence;
        public byte Phase;
    }

    public struct RelayAStabilizationTelemetry : INetworkStruct
    {
        public Vector3 Controls;
        public Vector3 Readings;
        public NetworkBool Running;
        public float Progress;
        public byte WarningFault;
        public byte ActiveFault;
        public Vector2 FaultTimers;
        public int RecoveredFaults;
    }

    /// <summary>
    /// Match roster entry retained after a disconnected player's object is despawned.
    /// The state authority is the only writer; terminal entries travel with the match result.
    /// </summary>
    public struct ResultRosterEntry : INetworkStruct
    {
        public NetworkBool Present;
        public NetworkId PlayerObjectId;
        public NetworkString<_64> BackendUserId;
        public NetworkString<_32> Name;
        public NetworkBool Disconnected;
        public NetworkBool HasLifeState;
        public NetworkPlayerLifeStatus LifeStatus;
        public int DownCount;
        public int ReviveCount;
        public int RescuesPerformed;
        public NetworkBool HasObjectiveContribution;
        public int ObjectiveActions;
    }

    public enum NetworkMatchPhase
    {
        CoreObjective = 0,
        Puzzle = 1,
        SecurityHold = 2,
        FinalHunt = 3,
        Escape = 4,
        MatchEnded = 5,
        Zone2Objective = 6,
        Zone3FindFrigate = 7,
        Zone3PushFrigate = 8,
    }

    public enum NetworkMatchStatus
    {
        Running = 0,
        Ended = 1,
    }

    public enum NetworkMatchResult
    {
        None = 0,
        Win = 1,
        Lose = 2,
    }

    public enum NetworkMatchEndReason
    {
        None = 0,
        PlayerEscaped = 1,
        EscapeTimeout = 2,
        MatchTimeout = 3,
        AllPlayersEliminated = 4,
        ObjectiveCompleted = 5,
    }

    public static class NetworkMatchStateRules
    {
        public static bool IsChargePhase(NetworkMatchPhase phase, bool flooded)
            => phase == (flooded ? NetworkMatchPhase.Zone3FindFrigate : NetworkMatchPhase.Zone3PushFrigate);
        public static float ObjectiveCompletion(NetworkMatchPhase phase, NetworkMatchResult result,
            float cores, float security, float transport)
        {
            if (result == NetworkMatchResult.Win) return 1f;
            return phase switch
            {
                NetworkMatchPhase.CoreObjective => .25f * Mathf.Clamp01(cores),
                NetworkMatchPhase.Zone2Objective or NetworkMatchPhase.Puzzle or NetworkMatchPhase.SecurityHold
                    => .25f + .25f * Mathf.Clamp01(security),
                NetworkMatchPhase.Zone3FindFrigate or NetworkMatchPhase.Zone3PushFrigate
                    => .5f + .25f * Mathf.Clamp01(transport),
                NetworkMatchPhase.FinalHunt or NetworkMatchPhase.Escape => .75f,
                _ => 0f
            };
        }

        public static bool CanApplyAEDv2Gameplay(
            bool enabled,
            ScenarioResolutionMode mode,
            MatchDifficulty difficulty) =>
            enabled
            && mode == ScenarioResolutionMode.Adaptive
            && difficulty == MatchDifficulty.Normal;

        public static bool CanAdvance(
            NetworkMatchStatus status,
            NetworkMatchPhase current,
            NetworkMatchPhase expected,
            NetworkMatchPhase next) =>
            status == NetworkMatchStatus.Running
            && current == expected
            && next != current
            && next != NetworkMatchPhase.MatchEnded;

        public static bool CanEnd(NetworkMatchStatus status, NetworkMatchResult result) =>
            status == NetworkMatchStatus.Running
            && result != NetworkMatchResult.None;

        public static bool IsObjectiveMutationAllowed(
            NetworkMatchStatus status,
            NetworkMatchPhase current,
            NetworkMatchPhase required) =>
            status == NetworkMatchStatus.Running && current == required;
    }

    /// <summary>Host-owned match FSM. Objective state stays in its authoritative source object.</summary>
    [DisallowMultipleComponent]
    public sealed partial class NetworkMatchState : NetworkBehaviour
    {
        public const float DefaultMatchDurationSeconds = 7200f;
        public const float DefaultEscapeDurationSeconds = 45f;
        public const float MinimumPowerTransferEscapeDurationSeconds = 600f;

        public static event Action<NetworkMatchState> StateChanged;

        [SerializeField, Min(1f)] private float _escapeDurationSeconds = DefaultEscapeDurationSeconds;
        [SerializeField, Min(1f)] private float _matchDurationSeconds = DefaultMatchDurationSeconds;
        private float EffectiveMatchDurationSeconds =>
            RemoteFixedBalanceSnapshot.GameplayValue("missionDurationSeconds", _matchDurationSeconds);
        [SerializeField, Min(0.1f)] private float _resultTransitionDelaySeconds = 1f;
        [SerializeField, Min(0.1f)] private float _zone2InteractionDistance = 3f;
        [SerializeField, Min(0.1f)] private float _zoneAccessCooldownSeconds = 5f;
        [SerializeField, Min(1)] private int _zoneAccessFailuresBeforeCooldown = 3;
        [SerializeField, Min(1f)] private float _securityHoldRelayRetryWindowSeconds = 300f;

        [Header("Team Tool World Spawn")]
        [SerializeField] private TeamToolPickupCatalog _teamToolPickupCatalog;
        [SerializeField, Min(0f)] private float _teamToolSpawnMinimumSpacing = 6f;

        [Networked] internal NetworkBool IsAutomaticSoloMatch { get; private set; }
        [Networked] private NetworkBool TeamToolWorldSpawnInitialized { get; set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkMatchPhase CurrentPhase { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkMatchStatus Status { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkMatchResult Result { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkMatchEndReason EndReason { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkString<_16> PowerAuthorizationCode { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkBool SecurityHoldCompleted { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkBool PowerAuthorizationAvailable { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkBool PowerPuzzleCompleted { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkBool RestoreMainPowerCompleted { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public Zone2MissionStage Zone2Stage { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public int RelayCompletionMask { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkBool SecurityTerminalDiscovered { get; private set; }

        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public NetworkBool ZoneDoorsUnlocked { get; private set; }

        [Networked] public PlayerRef RelayA1Operator { get; private set; }
        [Networked] public PlayerRef RelayA2Operator { get; private set; }
        [Networked] public PlayerRef RelayB1Operator { get; private set; }
        [Networked] public PlayerRef RelayB2Operator { get; private set; }
        [Networked] public int RelayA1AttemptSeed { get; private set; }
        [Networked] public int RelayA1CircuitScenario { get; private set; }
        [Networked] public RelayAStabilizationTelemetry RelayA1Stabilization { get; private set; }
        [Networked] public RelayAStabilizationTelemetry RelayA2Stabilization { get; private set; }
        [Networked] public RelayABreakerTelemetry RelayA1Breakers { get; private set; }
        [Networked] public RelayABreakerTelemetry RelayA2Breakers { get; private set; }
        [Networked] public ulong RelayA1CircuitRotations { get; private set; }
        [Networked] public byte RelayA1CircuitPhase { get; private set; }
        [Networked] public ulong RelayA1CircuitPowered { get; private set; }
        [Networked] public int RelayA1CircuitMissing { get; private set; }
        [Networked] public NetworkBool RelayA1CircuitTrip { get; private set; }
        [Networked] public NetworkBool RelayA1CircuitFaultActive { get; private set; }
        [Networked] public int RelayA1FailedCell { get; private set; }
        [Networked] public int RelayA1CircuitTestSequence { get; private set; }
        [Networked] public int RelayA2AttemptSeed { get; private set; }
        [Networked] public int RelayA2CircuitScenario { get; private set; }
        [Networked] public ulong RelayA2CircuitRotations { get; private set; }
        [Networked] public byte RelayA2CircuitPhase { get; private set; }
        [Networked] public ulong RelayA2CircuitPowered { get; private set; }
        [Networked] public int RelayA2CircuitMissing { get; private set; }
        [Networked] public NetworkBool RelayA2CircuitTrip { get; private set; }
        [Networked] public NetworkBool RelayA2CircuitFaultActive { get; private set; }
        [Networked] public int RelayA2FailedCell { get; private set; }
        [Networked] public int RelayA2CircuitTestSequence { get; private set; }
        [Networked] public int RelayB1AttemptSeed { get; private set; }
        [Networked] public int RelayB1PresetIndex { get; private set; }
        [Networked] public int RelayB1Channel { get; private set; }
        [Networked] public float RelayB1Frequency { get; private set; }
        [Networked] public float RelayB1Phase { get; private set; }
        [Networked] public NetworkBool RelayB1Synchronizing { get; private set; }
        [Networked] public NetworkBool RelayB1Scanned { get; private set; }
        [Networked] public int RelayB1Slot1 { get; private set; }
        [Networked] public int RelayB1Slot2 { get; private set; }
        [Networked] public NetworkBool RelayB1Tested { get; private set; }
        [Networked] public int RelayB1CleanSeed { get; private set; }
        [Networked] public float RelayB1SyncProgress { get; private set; }
        [Networked] public RelayBDecodeTelemetry RelayB1Decoder { get; private set; }
        [Networked] public RelayBDecodeTelemetry RelayB2Decoder { get; private set; }
        [Networked] public NetworkBool RelayB1DriftActive { get; private set; }
        [Networked] public NetworkBool RelayB1DriftWarning { get; private set; }
        [Networked] public int RelayB2AttemptSeed { get; private set; }
        [Networked] public int RelayB2PresetIndex { get; private set; }
        [Networked] public int RelayB2Channel { get; private set; }
        [Networked] public float RelayB2Frequency { get; private set; }
        [Networked] public float RelayB2Phase { get; private set; }
        [Networked] public NetworkBool RelayB2Synchronizing { get; private set; }
        [Networked] public NetworkBool RelayB2Scanned { get; private set; }
        [Networked] public int RelayB2Slot1 { get; private set; }
        [Networked] public int RelayB2Slot2 { get; private set; }
        [Networked] public NetworkBool RelayB2Tested { get; private set; }
        [Networked] public int RelayB2CleanSeed { get; private set; }
        [Networked] public float RelayB2SyncProgress { get; private set; }
        [Networked] public NetworkBool RelayB2DriftActive { get; private set; }
        [Networked] public NetworkBool RelayB2DriftWarning { get; private set; }
        [Networked] private NetworkBool Zone2RelayRuntimeInitialized { get; set; }
        [Networked] public PlayerRef SecurityHoldOperator { get; private set; }
        [Networked] public PlayerRef SecurityHoldOperator2 { get; private set; }
        [Networked] public PlayerRef SecurityHoldOperator3 { get; private set; }
        [Networked] public PlayerRef SecurityHoldOperator4 { get; private set; }
        private readonly TickTimer[] _securityHoldLeases = new TickTimer[4];
        private const float FrigateNoiseLinearMotionThreshold = 0.005f;
        private const float FrigateNoiseAngularMotionThreshold = 0.25f;
        private static readonly RuntimeNoiseCatalog RelayNoiseCatalog = RuntimeNoiseCatalog.CreateDefault();
        private TickTimer _relayA1NoiseTimer;
        private TickTimer _relayA2NoiseTimer;
        private TickTimer _relayB1NoiseTimer;
        private TickTimer _relayB2NoiseTimer;
        private long _relayA1NoiseSequence;
        private long _relayA2NoiseSequence;
        private long _relayB1NoiseSequence;
        private long _relayB2NoiseSequence;
        private readonly TickTimer[] _relayOverloadNoiseTimers = new TickTimer[4];
        private readonly long[] _relayOverloadNoiseSequences = new long[4];
        private long _securityHoldNoiseSequence;
        private TickTimer _securityHoldNoiseTimer;
        private TickTimer _frigateNoiseTimer;
        private long _frigateNoiseSequence;
        private bool _hasFrigateNoisePose;
        private Vector3 _lastFrigateNoisePosition;
        private Quaternion _lastFrigateNoiseRotation;
        private TickTimer _zone3ChargeLease;
        private TickTimer _zone3ChargeNoiseTimer;
        private long _zone3ChargeNoiseSequence;
        [Networked] public float SecurityHoldDurationSeconds { get; private set; }
        [Networked] public float SecurityHoldAccumulatedSeconds { get; private set; }
        [Networked] private TickTimer RelayRepairWindowTimer { get; set; }
        [Networked] private TickTimer RelayRepairResetNoticeTimer { get; set; }
        [Networked] public int ZoneAccessFailureCount { get; private set; }
        [Networked] private TickTimer ZoneAccessCooldown { get; set; }

        [Networked] public NetworkId ObjectiveSourceId { get; private set; }
        [Networked] public NetworkId EscapeDoorId { get; private set; }
        [Networked] public PlayerRef LastActor { get; private set; }
        [Networked] public int FinalSurvivorCount { get; private set; }
        [Networked] public Vector3 Zone3FrigatePosition { get; private set; }
        [Networked] public Quaternion Zone3FrigateRotation { get; private set; }
        [Networked] public PlayerRef Zone3Pusher { get; private set; }
        [Networked] public NetworkBool Zone3ConvoyInitialized { get; private set; }
        [Networked] public int Zone3FuelPointsRemaining { get; private set; }
        [Networked] public int Zone3ConvoyCurrentPoint { get; private set; }
        [Networked] public int Zone3ConvoyTargetPoint { get; private set; }
        [Networked] public NetworkBool Zone3ConvoyRouteLocked { get; private set; }
        [Networked] public NetworkBool Zone3ConvoyWaitingForRoute { get; private set; }
        [Networked] public PlayerRef Zone3RefuelOperator { get; private set; }
        [Networked] private TickTimer Zone3RefuelTimer { get; set; }
        private TickTimer _zone3RefuelLease;
        private long _zone3RefuelNoiseSequence;
        public float Zone3RefuelProgress01 => Zone3RefuelOperator.IsRealPlayer && Runner != null
            ? Mathf.Clamp01(1f - (Zone3RefuelTimer.RemainingTime(Runner) ?? 0f) /
                RemoteGameplayValue(RemoteGameplayPresentation.RefuelSeconds, Zone3FuelRules.InsertDurationSeconds)) : 0f;
        [Networked] public PlayerRef Zone3ChargeOperator { get; private set; }
        [Networked] public float Zone3ChargeDurationSeconds { get; private set; }
        [Networked] public float Zone3ChargeAccumulatedSeconds { get; private set; }
        [Networked] public uint PhaseOrdinal { get; private set; }
        [Networked] public uint EndOrdinal { get; private set; }
        [Networked] public float FinalDurationSeconds { get; private set; }
        [Networked] public float FinalObjectiveCompletion { get; private set; }
        [Networked] public NetworkBool DebugCheatsUsed { get; private set; }

        public void MarkDebugCheatsUsed()
        {
            if (HasValidNetworkObject() && Object.HasStateAuthority) DebugCheatsUsed = true;
        }
        [Networked] public ResultRosterEntry ResultRoster0 { get; private set; }
        [Networked] public ResultRosterEntry ResultRoster1 { get; private set; }
        [Networked] public ResultRosterEntry ResultRoster2 { get; private set; }
        [Networked] public ResultRosterEntry ResultRoster3 { get; private set; }
        [Networked] private TickTimer EscapeTimer { get; set; }
        [Networked] public float EscapeDurationSeconds { get; private set; }
        [Networked] private TickTimer MatchTimer { get; set; }
        [Networked] private TickTimer ReturnToResultTimer { get; set; }
        [Networked] private NetworkBool ReturnToResultRequested { get; set; }
        [Networked, OnChangedRender(nameof(HandleReplicatedStateChanged))]
        public uint ScenarioConfigRevision { get; private set; }
        [Networked] public uint AEDv2PlanRevision { get; private set; }
        [Networked] public NetworkString<_64> AEDv2PlanFingerprint { get; private set; }
        [Networked] public NetworkBool HasAppliedScenarioConfig { get; private set; }
        [Networked] public NetworkString<_64> AppliedScenarioConfigVersion { get; private set; }
        [Networked] public NetworkString<_64> AppliedScenarioPolicyVersion { get; private set; }
        [Networked] public NetworkString<_64> AppliedScenarioMapId { get; private set; }
        [Networked] public NetworkString<_64> AppliedScenarioMonsterType { get; private set; }
        [Networked] public NetworkString<_64> AppliedScenarioObjectiveSpawnSetId { get; private set; }
        [Networked] public NetworkString<_64> AppliedScenarioRouteModifier { get; private set; }
        [Networked] public NetworkString<_64> AppliedScenarioFallbackConfigId { get; private set; }
        [Networked] public int ScenarioConfigSourceValue { get; private set; }
        [Networked] public int ScenarioSupportItemBudget { get; private set; }
        [Networked] private NetworkBool ScenarioConfigManaged { get; set; }
        [Networked] public double ScenarioDetectionFillRate { get; private set; }
        [Networked] public double ScenarioDetectionDecayRate { get; private set; }
        [Networked] public double ScenarioChaseSpeed { get; private set; }
        [Networked] public double ScenarioSearchDuration { get; private set; }
        [Networked] public double ScenarioEscapeDoorTimerSeconds { get; private set; }

        public static NetworkMatchState Instance { get; private set; }
        public static event Action<Zone2AccessCodeResult> LocalZoneAccessCodeRequestCompleted;

        public int CompletedRelayCount => (RelayCompletionMask & 1) + ((RelayCompletionMask >> 1) & 1) + ((RelayCompletionMask >> 2) & 1) + ((RelayCompletionMask >> 3) & 1);
        public bool AreAllRelaysOnline => (RelayCompletionMask & 0x0F) == 0x0F;
        public int PowerRelaysOnline => (RelayCompletionMask & 1) + ((RelayCompletionMask >> 1) & 1);
        public int DataRelaysOnline => ((RelayCompletionMask >> 2) & 1) + ((RelayCompletionMask >> 3) & 1);
        public int SecurityHoldParticipantCount => (SecurityHoldOperator.IsNone ? 0 : 1)
            + (SecurityHoldOperator2.IsNone ? 0 : 1)
            + (SecurityHoldOperator3.IsNone ? 0 : 1)
            + (SecurityHoldOperator4.IsNone ? 0 : 1);
        public float SecurityHoldEstimatedRemainingSeconds
        {
            get
            {
                float rate = SecurityHoldWorkRate(SecurityHoldParticipantCount);
                return rate > 0f
                    ? Mathf.Max(0f, SecurityHoldDurationSeconds - SecurityHoldAccumulatedSeconds) / rate
                    : 0f;
            }
        }
        public bool IsSecurityHoldRunning => !SecurityHoldCompleted
            && CurrentPhase == NetworkMatchPhase.Zone2Objective
            && Zone2Stage == Zone2MissionStage.SecurityHold
            && SecurityHoldParticipantCount > 0;
        public bool IsZone3Charging => NetworkMatchStateRules.IsChargePhase(CurrentPhase, FloodedMapMission.Instance != null)
            && Zone3ChargeOperator.IsRealPlayer;
        public float Zone3ChargeProgress01 => Zone3ChargeDurationSeconds > 0f
            ? Mathf.Clamp01(Zone3ChargeAccumulatedSeconds / Zone3ChargeDurationSeconds) : 0f;
        public float SecurityHoldProgress01
        {
            get
            {
                if (SecurityHoldCompleted) return 1f;
                float duration = Mathf.Max(0f, SecurityHoldDurationSeconds);
                if (duration <= 0f) return 0f;
                return Mathf.Clamp01(SecurityHoldAccumulatedSeconds / duration);
            }
        }
        public bool IsZoneAccessCooldownActive => ZoneAccessCooldown.IsRunning
            && Runner != null
            && !ZoneAccessCooldown.Expired(Runner);
        public float ZoneAccessCooldownRemainingSeconds => IsZoneAccessCooldownActive
            ? Remaining(ZoneAccessCooldown)
            : 0f;
        public bool IsRelayRepairWindowRunning => RelayRepairWindowTimer.IsRunning
            && Runner != null
            && !RelayRepairWindowTimer.Expired(Runner);
        public float RelayRepairWindowRemainingSeconds => IsRelayRepairWindowRunning
            ? Remaining(RelayRepairWindowTimer)
            : 0f;
        public bool IsRelayRepairResetNoticeActive => RelayRepairResetNoticeTimer.IsRunning
            && Runner != null && !RelayRepairResetNoticeTimer.Expired(Runner);
        public bool HasInitializedZone2RelayRuntime => Zone2RelayRuntimeInitialized;

        private MatchFlowController _legacyMatchFlow;
        private EscapeDoorCountdown _legacyEscapeCountdown;
        private bool _scenarioDecisionWindowOpen;
        private ScenarioDecisionPoint _scenarioDecisionWindowPoint;
        private string _scenarioDecisionWindowPhaseContext =
            string.Empty;
        private uint _lastPublishedScenarioConfigRevision;
        private Guid _lastPublishedScenarioConfigMatchId;
        private uint _lastLoggedFusionScenarioConfigRevision;
        private bool _endingForTeamDowned;
        private string _serverGeneratedAuthCode;
        private readonly AEDv2BoundaryCoordinator _aedv2Boundary =
            new AEDv2BoundaryCoordinator();

        public bool IsEnded => Status == NetworkMatchStatus.Ended;
        public bool IsEscapeTimerRunning =>
            (CurrentPhase == NetworkMatchPhase.FinalHunt
             || CurrentPhase == NetworkMatchPhase.Escape)
            && EscapeTimer.IsRunning;
        public float EscapeRemainingSeconds => Remaining(EscapeTimer);
        public float MatchRemainingSeconds => IsGameplayReleased ? Remaining(MatchTimer) : EffectiveMatchDurationSeconds;
        public float CurrentScenarioEscapeDoorTimerSeconds =>
            Mathf.Max(
                0.1f,
                RemoteFixedBalanceSnapshot.GameplayValue("escapeSeconds", (float)(
                    ScenarioEscapeDoorTimerSeconds > 0d
                        ? ScenarioEscapeDoorTimerSeconds
                        : _escapeDurationSeconds)));
        public ScenarioConfig CurrentAppliedScenarioConfig
        {
            get
            {
                return TryBuildReplicatedScenarioConfig(
                    out var config)
                    ? config
                    : null;
            }
        }

        public bool TryGetAppliedScenarioConfig(
            out ScenarioConfig config)
        {
            return TryBuildReplicatedScenarioConfig(
                out config);
        }

        public enum RemoteGameplayPresentation
        {
            InventorySlots, ReviveCap, ToolPickupDistance, ScannerDuration, ScannerCooldown,
            ScannerRange, RelaySyncSeconds, RelayCodeAttempts, FuelCapacity, RefuelSeconds
        }

        private static readonly string[] RemoteGameplayKeys =
        {
            "inventorySlots", "revivesPerZone", "toolPickupDistance", "scannerDuration", "scannerCooldown",
            "scannerRange", "relaySyncSeconds", "relayCodeAttempts", "convoyFuelCapacity", "convoyRefuelSeconds"
        };

        [Networked, Capacity(10)] private NetworkArray<float> RemoteGameplayValues => default;

        public static float RemoteGameplayValue(RemoteGameplayPresentation key, float fallback)
        {
            var state = Instance;
            if (state == null || state.Object == null || !state.Object.IsValid) return fallback;
            float encoded = state.RemoteGameplayValues.Get((int)key);
            return encoded > 0f ? encoded - 1f : fallback;
        }

        private void InitializeRemoteGameplayPresentation()
        {
            for (int i = 0; i < RemoteGameplayKeys.Length; i++)
                RemoteGameplayValues.Set(i, 1f + RemoteFixedBalanceSnapshot.GameplayValue(RemoteGameplayKeys[i], -1f));
        }

        public override void Spawned()
        {
            EchoProtocol.Audio.GameAudioRuntime.RegisterEmitter(this);
            Instance = this;
            _lastLoggedFusionScenarioConfigRevision = 0;
            ResultSession.Clear();
            NetworkPlayerLifeState.StateChanged += HandlePlayerLifeStateChanged;
            ResolveLegacyPresentation();
            if (Object.HasStateAuthority
                && !NetworkBootstrap.IsHostMigrationResumeActive)
            {
                IsAutomaticSoloMatch = MatchAuthorityRuntime.Instance is { HasAutomaticBalance: true, StartedRosterCount: 1 };
                InitializeRemoteGameplayPresentation();
                CurrentPhase = NetworkMatchPhase.CoreObjective;
                Zone2Stage = Zone2MissionStage.Zone1CoreObjective;
                RelayCompletionMask = 0;
                SecurityTerminalDiscovered = false;
                ZoneDoorsUnlocked = false;
                ResetZone2AuthoritativeState();
                Status = NetworkMatchStatus.Running;
                Result = NetworkMatchResult.None;
                EndReason = NetworkMatchEndReason.None;
                ObjectiveSourceId = default;
                EscapeDoorId = default;
                LastActor = PlayerRef.None;
                FinalSurvivorCount = 0;
                Zone3Pusher = PlayerRef.None;
                Zone3ChargeOperator = PlayerRef.None;
                Zone3ChargeDurationSeconds = 0f;
                Zone3ChargeAccumulatedSeconds = 0f;
                PhaseOrdinal = 0;
                EndOrdinal = 0;
                FinalDurationSeconds = -1f;
                FinalObjectiveCompletion = -1f;
                DebugCheatsUsed = false;
                for (int i = 0; i < AlienHuntMission.AlienCount; i++) HuntCaptureCredited.Set(i, false);
                for (int i = 0; i < 3; i++) HuntFurnaceCreditMask.Set(i, 0);
                ResultRoster0 = default;
                ResultRoster1 = default;
                ResultRoster2 = default;
                ResultRoster3 = default;
                EscapeTimer = TickTimer.None;
                EscapeDurationSeconds = 0f;
                InitializeOpeningAuthoritative();
                MatchTimer = IsGameplayReleased
                    ? TickTimer.CreateFromSeconds(Runner, EffectiveMatchDurationSeconds) : TickTimer.None;
                ReturnToResultTimer = TickTimer.None;
                ReturnToResultRequested = false;
                _serverGeneratedAuthCode = UnityEngine.Random.Range(0, 10000).ToString("D4");
                PowerAuthorizationCode = string.Empty;
                SecurityHoldCompleted = false;
                PowerAuthorizationAvailable = false;
                PowerPuzzleCompleted = false;
                RestoreMainPowerCompleted = false;
                HasAppliedScenarioConfig = false;
                ScenarioConfigRevision = 0;
                AEDv2PlanRevision = 0;
                AEDv2PlanFingerprint = string.Empty;
                ResetV02ReplicatedState();
                ScenarioConfigSourceValue = 0;
                AppliedScenarioConfigVersion = default;
                AppliedScenarioPolicyVersion = default;
                AppliedScenarioMapId = default;
                AppliedScenarioMonsterType = default;
                AppliedScenarioObjectiveSpawnSetId = default;
                AppliedScenarioRouteModifier = default;
                AppliedScenarioFallbackConfigId = default;
                ScenarioSupportItemBudget = 0;
                ScenarioConfigManaged = false;
                ScenarioDetectionFillRate = 0d;
                ScenarioDetectionDecayRate = 0d;
                ScenarioChaseSpeed = 0d;
                ScenarioSearchDuration = 0d;
                ScenarioEscapeDoorTimerSeconds = 0d;
                OpenScenarioDecisionWindow(
                    ScenarioDecisionPoint.PreMatch,
                    "PRE_MATCH");

                try
                {
                    ResolveScenarioConfigAuthoritative(
                        ScenarioDecisionPoint.PreMatch,
                        "PRE_MATCH");
                }
                finally
                {
                    CloseScenarioDecisionWindow();
                }

                MatchAuthorityRuntime.Instance?.CommitStagedV02PreMatch(this);
                if (!IsAutomaticSoloMatch && !TeamToolWorldSpawnInitialized && !AlienHuntMission.Instance)
                {
                    var difficulty = MatchAuthorityRuntime.Instance != null
                        ? MatchAuthorityRuntime.Instance.Difficulty : MatchDifficulty.Normal;
                    var toolsPerZone = (int)RemoteFixedBalanceSnapshot.GameplayValue(
                        "toolsPerZone", MatchDifficultyProfiles.Get(difficulty).TeamToolsPerZone);
                    var baselinePerZone = Mathf.Max(
                        TeamToolWorldSpawn.RequiredToolCountPerZone,
                        toolsPerZone);

                    int supportBonus = ScenarioSupportItemBudget;
                    if (MatchAuthorityRuntime.Instance?.HasAutomaticBalance == true) supportBonus = 0;
                    if (difficulty == MatchDifficulty.Normal &&
                        MatchAuthorityRuntime.Instance != null &&
                        !MatchAuthorityRuntime.Instance.HasAutomaticBalance &&
                        MatchAuthorityRuntime.Instance.TryGetMatchId(out var tuningMatchId) &&
                        AEDv2Authority.TryGetApplied(tuningMatchId, out var tuning, out _))
                    {
                        supportBonus = Math.Max(
                            supportBonus,
                            tuning.SupportBonus);
                    }
                    // The bonus is TOTAL per match, distributed deterministically.
                    var extraZone1 = Math.Min(1, supportBonus);
                    var extraZone2 = Math.Min(1, Math.Max(0, supportBonus - 1));
                    var extraZone3 = Math.Max(0, supportBonus - 2);
                    TeamToolWorldSpawnInitialized = AEDV02PlanRevision > 0 &&
                        MatchAuthorityRuntime.Instance != null &&
                        AEDv2Authority.TryGetV02(MatchAuthorityRuntime.Instance.MatchId, out var v02Plan, out _)
                        ? TeamToolWorldSpawn.TrySpawnV02Zone(Runner, _teamToolPickupCatalog, MatchAuthorityRuntime.Instance.MatchId,
                            v02Plan, 1, V02SupplySpacing)
                        : TeamToolWorldSpawn.TrySpawnInitial(
                        Runner, _teamToolPickupCatalog,
                        (int)RemoteFixedBalanceSnapshot.GameplayValue("zone1ToolBudget", baselinePerZone) + extraZone1,
                        (int)RemoteFixedBalanceSnapshot.GameplayValue("zone2ToolBudget", baselinePerZone) + extraZone2,
                        (int)RemoteFixedBalanceSnapshot.GameplayValue("zone3ToolBudget", baselinePerZone) + extraZone3,
                        RemoteFixedBalanceSnapshot.GameplayValue("toolSpawnSpacing", _teamToolSpawnMinimumSpacing),
                        supportBonus > 0, allowOptionalShortfall: RemoteFixedBalanceSnapshot.Current?.schemaVersion == "RFB-2");

                }

                if ((TeamToolWorldSpawnInitialized || IsAutomaticSoloMatch) &&
                    MatchAuthorityRuntime.Instance != null &&
                    MatchAuthorityRuntime.Instance.TryGetMatchId(out var backendMatchId) &&
                    ScenarioConfigAuthorityRuntime.Instance != null)
                {
                    _ = ScenarioConfigAuthorityRuntime.Instance.ConfirmStagedBackendPreMatchAsync(
                        backendMatchId, CurrentAppliedScenarioConfig);
                }
            }

            if (Object != null
                && Object.HasStateAuthority
                && NetworkBootstrap.IsHostMigrationResumeActive
                && PowerAuthorizationAvailable
                && !string.IsNullOrEmpty(PowerAuthorizationCode.ToString()))
            {
                // Host Migration restores the replicated authorization code,
                // but this server-only cache is not Networked.
                _serverGeneratedAuthCode =
                    PowerAuthorizationCode.ToString();
            }

            if (Object == null || !Object.HasStateAuthority)
            {
                TryPublishReplicatedScenarioConfigToRegistry();
            }
            if (Object != null
                && Object.HasStateAuthority
                && NetworkBootstrap.IsHostMigrationResumeActive
                && CurrentPhase == NetworkMatchPhase.Zone2Objective
                && Zone2RelayRuntimeInitialized)
            {
                _hostMigrationZone2RestorePending = true;
                _hostMigrationZone2RestoreStartedAt = Time.unscaledTime;
                _hostMigrationZone2RestoreTimeoutLogged = false;
                RuntimeLog.Log(RuntimeLogCategory.MatchState,
                    "[MatchState] HM_ZONE2_REHYDRATE_PENDING|source=Spawned");
            }
            if (Object != null
                && Object.HasStateAuthority
                && NetworkBootstrap.IsHostMigrationResumeActive)
            {
                RuntimeLog.Log(RuntimeLogCategory.MatchState,
                    $"[MatchState] HM_MISSION_RESTORE|phase={CurrentPhase}|ordinal={PhaseOrdinal}|zone2Stage={Zone2Stage}|relayMask={RelayCompletionMask}|convoyInitialized={Zone3ConvoyInitialized}|convoyFuel={Zone3FuelPointsRemaining}");

                if (Zone3ConvoyInitialized
                    && (CurrentPhase == NetworkMatchPhase.Zone3FindFrigate
                        || CurrentPhase == NetworkMatchPhase.Zone3PushFrigate))
                {
                    // The scene-local convoy is not a NetworkObject; restore it
                    // from the replicated snapshot before authoritative ticking.
                    _hostMigrationZone3RestorePending = true;
                    _hostMigrationZone3RestoreStartedAt = Time.unscaledTime;
                    _hostMigrationZone3RestoreTimeoutLogged = false;
                }
            }

            ApplyPresentation(notifyListeners: true);
        }

        // Transient rehydration gate (not gameplay state, intentionally not [Networked]).
        private bool _hostMigrationZone2RestorePending;
        private float _hostMigrationZone2RestoreStartedAt;
        private bool _hostMigrationZone2RestoreTimeoutLogged;
        private bool _hostMigrationZone3RestorePending;
        private float _hostMigrationZone3RestoreStartedAt;
        private bool _hostMigrationZone3RestoreTimeoutLogged;
        private string _lastMissionCheckpointKey;
        private float _nextZone3CheckpointCheckAt;

        public override void Despawned(NetworkRunner runner, bool hasState)
        {
            ResultSession.Capture(this);
            _aedv2Boundary.Reset();
            if (Instance == this) Instance = null;
            NetworkPlayerLifeState.StateChanged -= HandlePlayerLifeStateChanged;
            _lastPublishedScenarioConfigRevision = 0;
            _lastPublishedScenarioConfigMatchId = Guid.Empty;
            _lastLoggedFusionScenarioConfigRevision = 0;
        }

        private static readonly Unity.Profiling.ProfilerMarker FixedTickMarker =
            new Unity.Profiling.ProfilerMarker("Echo.Match.FixedTick");
        private static readonly Unity.Profiling.ProfilerMarker Zone2TickMarker =
            new Unity.Profiling.ProfilerMarker("Echo.Match.Zone2Tick");
        private static readonly Unity.Profiling.ProfilerMarker RelayATickMarker =
            new Unity.Profiling.ProfilerMarker("Echo.Match.RelayA");
        private static readonly Unity.Profiling.ProfilerMarker RelayBTickMarker =
            new Unity.Profiling.ProfilerMarker("Echo.Match.RelayB");

        public override void FixedUpdateNetwork()
        {
            using var fixedTickScope = FixedTickMarker.Auto();
            if (!Object.HasStateAuthority
                || NetworkBootstrap.IsHostMigrationReconciliationPending)
                return;

            TickEnvironmentAudio();
            if (TickOpeningAuthoritative()) return;

            if (_aedv2Boundary.State == AEDv2BoundaryState.AwaitingReceipt
                && _aedv2Boundary.Transaction != null)
            {
                var pending = _aedv2Boundary.Transaction;
                _aedv2Boundary.TryReconcileReceipt(token =>
                    new AEDSnapshotApiService().ConfirmPlanAppliedAsync(
                        pending.MatchId, pending.DecisionId, pending.Plan.Fingerprint(), token));
            }

            if (_hostMigrationZone2RestorePending)
            {
                var director = Zone2MissionDirector.Instance;
                if (director == null
                    || !director.TryRehydrateAuthoritativeRelayRuntimeFromSnapshot(this))
                {
                    if (!_hostMigrationZone2RestoreTimeoutLogged
                        && Time.unscaledTime - _hostMigrationZone2RestoreStartedAt > 15f)
                    {
                        _hostMigrationZone2RestoreTimeoutLogged = true;
                        Debug.LogError(
                            "[MatchState] HM_ZONE2_REHYDRATE_STALLED|No Relay ticks/captures will run until snapshot state can be restored.");
                    }
                    return;
                }

                _hostMigrationZone2RestorePending = false;
                RuntimeLog.Log(RuntimeLogCategory.MatchState,
                    $"[MatchState] HM_ZONE2_REHYDRATE_OK|phase={CurrentPhase}|relayMask={RelayCompletionMask}|b1Seed={RelayB1Surge.Seed}|b2Seed={RelayB2Surge.Seed}");
            }

            if (_hostMigrationZone3RestorePending)
            {
                var zone3Director = Zone3MissionDirector.Instance;
                var convoy = zone3Director != null ? zone3Director.Convoy : null;
                var restoredPosition = Zone3FrigatePosition;
                bool invalidPose = restoredPosition.sqrMagnitude <= 1f
                    || float.IsNaN(restoredPosition.x) || float.IsNaN(restoredPosition.y)
                    || float.IsNaN(restoredPosition.z)
                    || float.IsInfinity(restoredPosition.x) || float.IsInfinity(restoredPosition.y)
                    || float.IsInfinity(restoredPosition.z);
                if (convoy == null || invalidPose)
                {
                    if (!_hostMigrationZone3RestoreTimeoutLogged
                        && Time.unscaledTime - _hostMigrationZone3RestoreStartedAt > 15f)
                    {
                        _hostMigrationZone3RestoreTimeoutLogged = true;
                        Debug.LogError($"[MatchState] HM_ZONE3_REHYDRATE_STALLED|convoyReady={convoy != null}|validPose={!invalidPose}|phase={CurrentPhase}|fuel={Zone3FuelPointsRemaining}");
                    }
                    // Never let an un-restored scene-local ship overwrite the
                    // networked convoy pose on the new Host's first tick.
                    return;
                }

                convoy.ApplyReplicatedState(Zone3ConvoyInitialized,
                    Zone3FuelPointsRemaining,
                    (Zone3ConvoyRoutePoint)Zone3ConvoyCurrentPoint,
                    (Zone3ConvoyRoutePoint)Zone3ConvoyTargetPoint,
                    Zone3ConvoyRouteLocked, Zone3ConvoyWaitingForRoute);
                convoy.ApplyReplicatedPose(Zone3FrigatePosition, Zone3FrigateRotation);
                _hostMigrationZone3RestorePending = false;
                RuntimeLog.Log(RuntimeLogCategory.MatchState,
                    $"[MatchState] HM_ZONE3_REHYDRATE_OK|position={Zone3FrigatePosition}|fuel={Zone3FuelPointsRemaining}|current={Zone3ConvoyCurrentPoint}|target={Zone3ConvoyTargetPoint}");
            }

            if (!IsEnded) RefreshResultRosterAuthoritative();

            if (IsEnded)
            {
                ResultSession.Capture(this);
                if (!ReturnToResultRequested && ReturnToResultTimer.Expired(Runner))
                {
                    if (Runner != null && Runner.IsSceneAuthority)
                    {
                        ReturnToResultRequested = true;
                        _ = Runner.LoadScene(EchoProtocol.Core.GameConstants.SceneResult,
                            UnityEngine.SceneManagement.LoadSceneMode.Single);
                    }
                }
                return;
            }

            TickV02Supply();
            TickMultiplayerMedkitSupply();

            if (MatchTimer.Expired(Runner))
            {
                CountFinalPlayers(out var escapedPlayers, out _, out _);
                TryEndMatch(escapedPlayers > 0 ? NetworkMatchResult.Win : NetworkMatchResult.Lose,
                    escapedPlayers > 0 ? NetworkMatchEndReason.PlayerEscaped : NetworkMatchEndReason.MatchTimeout,
                    PlayerRef.None);
                return;
            }

            if (AlienHuntMission.Instance != null)
            {
                TickAlienHunt();
                return;
            }

            if (CurrentPhase == NetworkMatchPhase.Zone2Objective)
            {
                using var zone2TickScope = Zone2TickMarker.Auto();
                if (!Zone2RelayRuntimeInitialized)
                {
                    InitializeZone2RelayRuntimeAuthoritative();
                }
                ReleaseInvalidRelayOperatorsAuthoritative();
                if (ShouldResetRelayRepairForSecurityHoldTimeout())
                {
                    ResetRelayRepairForRetryAuthoritative();
                    return;
                }
                EmitRelayRepairNoiseAuthoritative();
                AdvanceSecurityHoldAuthoritative();
                EmitSecurityHoldNoiseAuthoritative();
                var relayDirector = Zone2MissionDirector.Instance;
                if (relayDirector != null)
                {
                    if (relayDirector.RelayA1 != null)
                    {
                        using var relayAScope = RelayATickMarker.Auto();
                        CaptureRelayACircuitState(RelaySlot.RelayA_1, relayDirector.RelayA1);
                    }
                    if (relayDirector.RelayA2 != null)
                    {
                        using var relayAScope = RelayATickMarker.Auto();
                        CaptureRelayACircuitState(RelaySlot.RelayA_2, relayDirector.RelayA2);
                    }
                    if (relayDirector.RelayB1 != null)
                    {
                        using var relayBScope = RelayBTickMarker.Auto();
                        TickRelayBSurgeAuthoritative(RelaySlot.RelayB_1,relayDirector.RelayB1);
                        var b1Sync = relayDirector.RelayB1.Snapshot;
                        RelayB1SyncProgress = b1Sync.SyncProgressSeconds;
                        RelayB1Decoder = RelayBDecodeTelemetry.From(b1Sync.Decoder);
                        RelayB1DriftActive = b1Sync.IsDriftActive;
                        RelayB1DriftWarning = b1Sync.IsDriftWarning;
                    }
                    if (relayDirector.RelayB2 != null)
                    {
                        using var relayBScope = RelayBTickMarker.Auto();
                        TickRelayBSurgeAuthoritative(RelaySlot.RelayB_2,relayDirector.RelayB2);
                        var b2Sync = relayDirector.RelayB2.Snapshot;
                        RelayB2SyncProgress = b2Sync.SyncProgressSeconds;
                        RelayB2Decoder = RelayBDecodeTelemetry.From(b2Sync.Decoder);
                        RelayB2DriftActive = b2Sync.IsDriftActive;
                        RelayB2DriftWarning = b2Sync.IsDriftWarning;
                    }
                }
            }

            if (FloodedMapMission.Instance != null) TickFloodedMission();
            var zone3 = Zone3MissionDirector.Instance;
            if (zone3 != null && (CurrentPhase == NetworkMatchPhase.Zone3FindFrigate
                || CurrentPhase == NetworkMatchPhase.Zone3PushFrigate))
            {
                if (_zone3FuelSupply == null) _zone3FuelSupply = FindAnyObjectByType<Zone3FuelSupply>();
                _zone3FuelSupply?.EnsureInitialized(true);
                zone3.ReleaseInvalidAuthoritativePushers(IsZone3PusherValid);
                if (CurrentPhase == NetworkMatchPhase.Zone3PushFrigate)
                    zone3.TickConvoyAuthoritative(Runner.DeltaTime);
                UpdateZone3FrigatePoseAuthoritative(zone3.FrigatePosition,
                    zone3.Convoy != null ? zone3.Convoy.transform.rotation
                    : (zone3.Frigate != null ? zone3.Frigate.transform.rotation : Quaternion.identity));
                PublishZone3ConvoyState(zone3.Convoy);
                if (Time.unscaledTime >= _nextZone3CheckpointCheckAt)
                {
                    _nextZone3CheckpointCheckAt = Time.unscaledTime + 0.5f;
                    RequestMissionSnapshotCheckpointIfChanged();
                }
                AdvanceZone3RefuelAuthoritative();
                EmitFrigatePushNoiseAuthoritative(zone3);
            }
            if (CurrentPhase == NetworkMatchPhase.Zone3PushFrigate)
                AdvanceZone3ChargeAuthoritative();

            if (CurrentPhase == NetworkMatchPhase.FinalHunt && Zone3MissionDirector.IsSciFiSceneLoaded)
            {
                CountFinalPlayers(out var escapedCount, out _, out _, out _, out var ableToExitCount);
                if (escapedCount > 0 && ableToExitCount == 0)
                {
                    TryEndMatch(NetworkMatchResult.Win, NetworkMatchEndReason.PlayerEscaped, LastActor);
                    return;
                }
            }

            if (IsEscapeTimerRunning && EscapeTimer.Expired(Runner))
            {
                CountFinalPlayers(out var escapedCount, out _, out _);
                bool hasEscapedPlayer = escapedCount > 0;
                TryEndMatch(
                    hasEscapedPlayer ? NetworkMatchResult.Win : NetworkMatchResult.Lose,
                    hasEscapedPlayer ? NetworkMatchEndReason.PlayerEscaped : NetworkMatchEndReason.EscapeTimeout,
                    hasEscapedPlayer ? LastActor : PlayerRef.None);
            }
        }

        public override void Render()
        {
            ResultSession.Capture(this);
            if (Object != null
                && !Object.HasStateAuthority
                && HasAppliedScenarioConfig
                && ScenarioConfigRevision != 0)
            {
                TryPublishReplicatedScenarioConfigToRegistry();
            }

            TryLogFusionScenarioConfig();
            LogV02ReplicatedPlan();

            ApplyPresentation(
                notifyListeners: false);
        }

        public void InitializeAuthoritative(NetworkId objectiveSourceId, NetworkId escapeDoorId)
        {
            if (!Object.HasStateAuthority || !objectiveSourceId.IsValid) return;

            ObjectiveSourceId = objectiveSourceId;
            EscapeDoorId = escapeDoorId;
            HandleReplicatedStateChanged();
            RuntimeLog.Log(
                RuntimeLogCategory.MatchState,

                $"[MatchState] Initialized match={Object.Id}, objective={objectiveSourceId}, door={escapeDoorId}.");
        }

        public bool TryGetObjectiveProgress(out int current, out int required)
        {
            current = 0;
            required = 0;
            if (!TryResolveObjectiveSource(out var source)) return false;
            current = source.PlacedCoreCount;
            required = source.RequiredCoreCount;
            var allBoxes = FindObjectsByType<NetworkSectorBox>(FindObjectsInactive.Exclude);
            for (int i = 0; i < allBoxes.Length; i++)
            {
                var other = allBoxes[i];
                if (other != null && other != source)
                {
                    current += other.PlacedCoreCount;
                    required += other.RequiredCoreCount;
                }
            }
            return true;
        }

        public bool TryCompleteCoreObjective(NetworkSectorBox source)
        {
            if (CurrentPhase != NetworkMatchPhase.CoreObjective
                || !ValidateObjectiveSource(source))
            {
                return false;
            }

            var allBoxes = FindObjectsByType<NetworkSectorBox>(FindObjectsInactive.Exclude);
            for (int i = 0; i < allBoxes.Length; i++)
            {
                var box = allBoxes[i];
                if (box != null && !box.IsCoreObjectiveComplete)
                {
                    return false;
                }
            }

            ResetZone2AuthoritativeState();
            if (!InitializeZone2RelayRuntimeAuthoritative()) return false;
            Zone2Stage = Zone2MissionStage.FindSecurityTerminal;
            return TryAdvancePhase(NetworkMatchPhase.CoreObjective,
                NetworkMatchPhase.Zone2Objective, "CORE_COLLECTION");
        }

        public bool TryDiscoverSecurityTerminal(PlayerRef actor)
        {
            if (!Object.HasStateAuthority
                || IsEnded
                || CurrentPhase != NetworkMatchPhase.Zone2Objective
                || Zone2Stage != Zone2MissionStage.FindSecurityTerminal
                || !TryGetZone2Director(out var director)
                || director.SecurityTerminal == null
                || !TryValidateZone2Requester(
                    actor,
                    director.SecurityTerminal,
                    director.SecurityTerminal.MaxInteractorDistance))
            {
                return false;
            }

            EmitSecurityTerminalInteractionNoiseAuthoritative(
                actor,
                director.SecurityTerminal);
            SecurityTerminalDiscovered = true;
            MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(actor);
            Zone2Stage = Zone2MissionStage.RepairRelays;
            HandleReplicatedStateChanged();
            return true;
        }

        public bool RequestDiscoverSecurityTerminal()
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
            {
                return TryGetLocalRequester(out var requester)
                    && TryDiscoverSecurityTerminal(requester);
            }
            RpcDiscoverSecurityTerminal();
            return true;
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcDiscoverSecurityTerminal(RpcInfo info = default)
        {
            TryDiscoverSecurityTerminal(info.Source);
        }

        public bool TryReportRelayOnline(RelaySlot slot)
        {
            if (!Object.HasStateAuthority
                || IsEnded
                || CurrentPhase != NetworkMatchPhase.Zone2Objective
                || Zone2Stage != Zone2MissionStage.RepairRelays
                || !IsValidRelaySlot(slot)) return false;
            int bit = 1 << (int)slot;
            if ((RelayCompletionMask & bit) != 0) return false;

            RelayCompletionMask |= bit;
            var relayOperator = GetRelayOperator(slot);
            MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(relayOperator);
            SetRelayOperator(slot, PlayerRef.None);
            SetRelayActiveState(slot, false);
            Debug.Log($"[MatchState] Relay {slot} repaired. Online mask: {RelayCompletionMask} ({CompletedRelayCount}/4).");

            if (AreAllRelaysOnline)
            {
                Zone2Stage = Zone2MissionStage.SecurityHoldReady;
                RelayRepairWindowTimer = TickTimer.CreateFromSeconds(
                    Runner,
                    Mathf.Max(1f, RemoteFixedBalanceSnapshot.GameplayValue("relayRepairWindowSeconds", _securityHoldRelayRetryWindowSeconds)));
                Debug.Log("[MatchState] All 4 relays online. Stage -> SecurityHoldReady.");
            }

            HandleReplicatedStateChanged();
            return true;
        }

        public bool TryStartSecurityHold(PlayerRef actor)
        {
            return TryStartSecurityHoldAuthoritative(actor);
        }

        public bool TryCompleteSecurityHold(NetworkId sourceId)
        {
            // Legacy compatibility: scene objects cannot bypass the authoritative timer.
            return CompleteSecurityHoldAuthoritative();
        }

        public bool TrySubmitZoneAccessCode(PlayerRef requester, string code)
        {
            // Legacy compatibility: callers without an exact panel cannot satisfy target validation.
            return false;
        }

        public bool TrySubmitPowerCode(PlayerRef requester, string code)
        {
            return TrySubmitZoneAccessCode(requester, code);
        }

        public bool TryCompletePuzzle(NetworkId sourceId)
        {
            // Legacy compatibility: retired NetworkPowerPuzzle cannot unlock Zone 2.
            return false;
        }

        public bool VerifyPowerCode(string code)
        {
            return !string.IsNullOrEmpty(code) && code == _serverGeneratedAuthCode;
        }

        public bool RequestAcquireRelay(RelaySlot slot)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
            {
                return TryGetLocalRequester(out var requester)
                    && TryAcquireRelayAuthoritative(requester, slot);
            }
            RpcAcquireRelay((int)slot);
            return true;
        }

        public void RequestReleaseRelay(RelaySlot slot)
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var requester)) ReleaseRelayAuthoritative(requester, slot);
            }
            else RpcReleaseRelay((int)slot);
        }

        public bool RequestRelayARotate(RelaySlot slot, int cellIndex)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
                return TryGetLocalRequester(out var requester)
                    && TryRotateRelayACircuitAuthoritative(requester, slot, cellIndex);
            RpcRelayARotate((int)slot, cellIndex);
            return true;
        }

        public bool RequestRelayATest(RelaySlot slot)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
                return TryGetLocalRequester(out var requester)
                    && TryTestRelayACircuitAuthoritative(requester, slot);
            RpcRelayATest((int)slot);
            return true;
        }

        public bool RequestRelayAStabilizationControls(RelaySlot slot, Vector3 controls)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
                return TryGetLocalRequester(out var requester)
                    && TryRelayAStabilizationAuthoritative(requester, slot, controls, 0);
            RpcRelayAStabilization((int)slot, controls, 0);
            return true;
        }

        public bool RequestRelayABreaker(RelaySlot slot, int cell, bool reset)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
                return TryGetLocalRequester(out var requester)
                    && TryRelayABreakerAuthoritative(requester, slot, cell, reset);
            RpcRelayABreaker((int)slot, cell, reset);
            return true;
        }

        public bool RequestRelayAStabilizationRunning(RelaySlot slot, bool running)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
                return TryGetLocalRequester(out var requester)
                    && TryRelayAStabilizationAuthoritative(requester, slot, default, running ? 1 : 2);
            RpcRelayAStabilization((int)slot, default, running ? 1 : 2);
            return true;
        }

        public bool RequestRelayBControls(RelaySlot slot, int channel, float frequency, float phase)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
            {
                return TryGetLocalRequester(out var requester)
                    && TryApplyRelayBControlsAuthoritative(requester, slot, channel, frequency, phase);
            }
            RpcRelayBControls((int)slot, channel, frequency, phase);
            return true;
        }

        public bool RequestRelayBScan(RelaySlot slot)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
            {
                return TryGetLocalRequester(out var requester)
                    && TryRelayBActionAuthoritative(requester, slot, RelayBAction.Scan);
            }
            RpcRelayBScan((int)slot);
            return true;
        }

        public bool RequestRelayBSlot(RelaySlot slot, int slotIndex, RelayBModuleType module)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
                return TryGetLocalRequester(out var requester)
                    && TrySetRelayBSlotAuthoritative(requester, slot, slotIndex, module);
            RpcRelayBSlot((int)slot, slotIndex, (int)module);
            return true;
        }

        public bool RequestRelayBTest(RelaySlot slot)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
                return TryGetLocalRequester(out var requester)
                    && TryTestRelayBAuthoritative(requester, slot);
            RpcRelayBTest((int)slot);
            return true;
        }

        public bool RequestRelayBStartSync(RelaySlot slot)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
            {
                return TryGetLocalRequester(out var requester)
                    && TryRelayBActionAuthoritative(requester, slot, RelayBAction.StartSync);
            }
            RpcRelayBStartSync((int)slot);
            return true;
        }

        public bool RequestRelayBCancelSync(RelaySlot slot)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
            {
                return TryGetLocalRequester(out var requester)
                    && TryRelayBActionAuthoritative(requester, slot, RelayBAction.CancelSync);
            }
            RpcRelayBCancelSync((int)slot);
            return true;
        }

        public bool RequestStartSecurityHold()
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
            {
                return TryGetLocalRequester(out var requester)
                    && TryStartSecurityHoldAuthoritative(requester);
            }
            RpcStartSecurityHold();
            return true;
        }

        public void RequestCancelSecurityHold()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var requester)) PauseSecurityHoldAuthoritative(requester);
            }
            else RpcCancelSecurityHold();
        }

        public void RequestRefreshSecurityHold()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var requester)) RefreshSecurityHoldAuthoritative(requester);
            }
            else RpcRefreshSecurityHold();
        }

        public Zone2AccessSubmissionDisposition RequestSubmitZoneAccessCode(int panelIndex, string code)
        {
            if (!HasValidNetworkObject()) return Zone2AccessSubmissionDisposition.Rejected;
            if (Object.HasStateAuthority)
            {
                if (!TryGetLocalRequester(out var requester)) return Zone2AccessSubmissionDisposition.Rejected;
                TrySubmitZoneAccessCodeAuthoritative(requester, panelIndex, code, out var result);
                float cooldownSeconds = result == Zone2NetworkCommandResult.Cooldown
                    ? ZoneAccessCooldownRemainingSeconds
                    : 0f;

                LocalZoneAccessCodeRequestCompleted?.Invoke(
                    new Zone2AccessCodeResult(
                        panelIndex,
                        result,
                        cooldownSeconds));

                return result == Zone2NetworkCommandResult.Accepted
                    ? Zone2AccessSubmissionDisposition.Accepted
                    : Zone2AccessSubmissionDisposition.Rejected;
            }
            RpcSubmitZoneAccessCode(panelIndex, code);
            return Zone2AccessSubmissionDisposition.Pending;
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcAcquireRelay(int relaySlot, RpcInfo info = default) =>
            TryAcquireRelayAuthoritative(info.Source, (RelaySlot)relaySlot);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcReleaseRelay(int relaySlot, RpcInfo info = default) =>
            ReleaseRelayAuthoritative(info.Source, (RelaySlot)relaySlot);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayARotate(int relaySlot, int cellIndex, RpcInfo info = default) =>
            TryRotateRelayACircuitAuthoritative(info.Source, (RelaySlot)relaySlot, cellIndex);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayATest(int relaySlot, RpcInfo info = default) =>
            TryTestRelayACircuitAuthoritative(info.Source, (RelaySlot)relaySlot);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayABreaker(int relaySlot, int cell, bool reset, RpcInfo info = default) =>
            TryRelayABreakerAuthoritative(info.Source, (RelaySlot)relaySlot, cell, reset);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayBControls(int relaySlot, int channel, float frequency, float phase, RpcInfo info = default) =>
            TryApplyRelayBControlsAuthoritative(info.Source, (RelaySlot)relaySlot, channel, frequency, phase);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayAStabilization(int relaySlot, Vector3 controls, int action, RpcInfo info = default) =>
            TryRelayAStabilizationAuthoritative(info.Source, (RelaySlot)relaySlot, controls, action);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayBScan(int relaySlot, RpcInfo info = default) =>
            TryRelayBActionAuthoritative(info.Source, (RelaySlot)relaySlot, RelayBAction.Scan);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayBSlot(int relaySlot, int slotIndex, int module, RpcInfo info = default) =>
            TrySetRelayBSlotAuthoritative(info.Source, (RelaySlot)relaySlot, slotIndex, (RelayBModuleType)module);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayBTest(int relaySlot, RpcInfo info = default) =>
            TryTestRelayBAuthoritative(info.Source, (RelaySlot)relaySlot);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayBStartSync(int relaySlot, RpcInfo info = default) =>
            TryRelayBActionAuthoritative(info.Source, (RelaySlot)relaySlot, RelayBAction.StartSync);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayBCancelSync(int relaySlot, RpcInfo info = default) =>
            TryRelayBActionAuthoritative(info.Source, (RelaySlot)relaySlot, RelayBAction.CancelSync);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcStartSecurityHold(RpcInfo info = default) => TryStartSecurityHoldAuthoritative(info.Source);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcCancelSecurityHold(RpcInfo info = default) => PauseSecurityHoldAuthoritative(info.Source);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRefreshSecurityHold(RpcInfo info = default) => RefreshSecurityHoldAuthoritative(info.Source);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcSubmitZoneAccessCode(int panelIndex, string code, RpcInfo info = default)
        {
            TrySubmitZoneAccessCodeAuthoritative(info.Source, panelIndex, code, out var result);
            float cooldownSeconds = result == Zone2NetworkCommandResult.Cooldown
                ? ZoneAccessCooldownRemainingSeconds
                : 0f;

            if (info.Source.IsRealPlayer) RpcZoneAccessCodeResult(info.Source, panelIndex, (int)result, cooldownSeconds);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void RpcZoneAccessCodeResult([RpcTarget] PlayerRef target, int panelIndex, int result, float cooldownSeconds)
        {
            LocalZoneAccessCodeRequestCompleted?.Invoke(
                new Zone2AccessCodeResult(
                    panelIndex,
                    (Zone2NetworkCommandResult)result,
                    cooldownSeconds));
        }

        private bool TryAcquireRelayAuthoritative(PlayerRef requester, RelaySlot slot)
        {
            if (!TryValidateRelayCommand(requester, slot, out var target)) return false;
            var current = GetRelayOperator(slot);
            if (!current.IsNone && current != requester) return false;
            SetRelayOperator(slot, requester);
            EmitRelayInteractionNoiseAuthoritative(requester, slot, target);
            HandleReplicatedStateChanged();
            return true;
        }

        private void ReleaseRelayAuthoritative(PlayerRef requester, RelaySlot slot)
        {
            if (Object == null
                || !Object.HasStateAuthority
                || !IsValidRelaySlot(slot)
                || !requester.IsRealPlayer
                || GetRelayOperator(slot) != requester)
            {
                return;
            }

            SetRelayOperator(
                slot,
                PlayerRef.None);

            HandleReplicatedStateChanged();
        }

        private bool TryRotateRelayACircuitAuthoritative(PlayerRef requester, RelaySlot slot, int cellIndex)
        {
            if ((slot != RelaySlot.RelayA_1 && slot != RelaySlot.RelayA_2)
                || !TryValidateRelayCommand(requester, slot, out var target)
                || GetRelayOperator(slot) != requester) return false;
            var controller = (RelayAController)target;
            if (!controller.RotateCircuitTile(cellIndex)) return false;
            CaptureRelayACircuitState(slot, controller);
            HandleReplicatedStateChanged();
            return true;
        }

        private bool TryTestRelayACircuitAuthoritative(PlayerRef requester, RelaySlot slot)
        {
            if ((slot != RelaySlot.RelayA_1 && slot != RelaySlot.RelayA_2)
                || !TryValidateRelayCommand(requester, slot, out var target)
                || GetRelayOperator(slot) != requester) return false;
            var controller = (RelayAController)target;
            if (!controller.TestCircuit()) return false;
            CaptureRelayACircuitState(slot, controller);
            HandleReplicatedStateChanged();
            return true;
        }

        private void CaptureRelayACircuitState(RelaySlot slot, RelayAController controller)
        {
            var breakers = controller.Circuit.Breakers.Snapshot;
            var breakerTelemetry = new RelayABreakerTelemetry
            {
                Red = breakers.Red, Pulse = breakers.Pulse, Pattern = breakers.PatternIndex,
                Moves = breakers.Moves, Sequence = breakers.Sequence, Phase = (byte)breakers.Phase,
            };
            if (slot == RelaySlot.RelayA_1) RelayA1Breakers = breakerTelemetry;
            else RelayA2Breakers = breakerTelemetry;
            var stabilization = controller.Circuit.Stabilization.Snapshot;
            var telemetry = new RelayAStabilizationTelemetry
            {
                Controls = stabilization.Controls,
                Readings = new Vector3(stabilization.Outputs.Voltage, stabilization.Outputs.Frequency, stabilization.Outputs.LoadBalance),
                Running = stabilization.IsRunning,
                Progress = stabilization.StabilitySeconds,
                WarningFault = (byte)stabilization.WarningFault,
                ActiveFault = (byte)stabilization.ActiveFault,
                FaultTimers = new Vector2(stabilization.FaultWarningRemaining, stabilization.FaultActiveRemaining),
                RecoveredFaults = stabilization.RecoveredFaults,
            };
            if (slot == RelaySlot.RelayA_1) RelayA1Stabilization = telemetry;
            else RelayA2Stabilization = telemetry;
            var state = controller.CircuitSnapshot;
            ulong rotations = controller.Circuit.PackedRotations;
            if (slot == RelaySlot.RelayA_1)
            {
                RelayA1CircuitScenario = state.ScenarioIndex;
                RelayA1CircuitRotations = rotations;
                RelayA1CircuitPhase = (byte)state.Phase;
                RelayA1CircuitPowered = state.Powered;
                RelayA1CircuitMissing = state.MissingTargets;
                RelayA1CircuitTrip = state.FaultPowered;
                RelayA1CircuitFaultActive = state.FaultActive;
                RelayA1FailedCell = state.Scenario.FailedCell;
                RelayA1CircuitTestSequence = state.TestSequence;
            }
            else
            {
                RelayA2CircuitScenario = state.ScenarioIndex;
                RelayA2CircuitRotations = rotations;
                RelayA2CircuitPhase = (byte)state.Phase;
                RelayA2CircuitPowered = state.Powered;
                RelayA2CircuitMissing = state.MissingTargets;
                RelayA2CircuitTrip = state.FaultPowered;
                RelayA2CircuitFaultActive = state.FaultActive;
                RelayA2FailedCell = state.Scenario.FailedCell;
                RelayA2CircuitTestSequence = state.TestSequence;
            }
        }

        private bool TryRelayABreakerAuthoritative(PlayerRef requester, RelaySlot slot, int cell, bool reset)
        {
            if ((slot != RelaySlot.RelayA_1 && slot != RelaySlot.RelayA_2)
                || !TryValidateRelayCommand(requester, slot, out var target)
                || GetRelayOperator(slot) != requester) return false;
            var controller = (RelayAController)target;
            if (!(reset ? controller.ResetBreakers() : controller.PressBreaker(cell))) return false;
            CaptureRelayACircuitState(slot, controller);
            HandleReplicatedStateChanged();
            return true;
        }

        public bool RequestRelayBTransmit(RelaySlot slot, int packed, int round, int attempt)
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
                return TryGetLocalRequester(out var requester)
                    && TryTransmitRelayBAuthoritative(requester, slot, packed, round, attempt);
            RpcRelayBTransmit((int)slot, packed, round, attempt);
            return true;
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRelayBTransmit(int relaySlot, int packed, int round, int attempt, RpcInfo info = default) =>
            TryTransmitRelayBAuthoritative(info.Source, (RelaySlot)relaySlot, packed, round, attempt);

        private bool TryTransmitRelayBAuthoritative(PlayerRef requester, RelaySlot slot, int packed, int round, int attempt)
        {
            if (!IsRelayBSlot(slot) || !RelayBDecoder.IsValidCode(packed)
                || !TryValidateRelayCommand(requester, slot, out var target)) return false;
            var controller = (RelayBController)target;
            var state = controller.Snapshot.Decoder;
            if (!controller.Simulation.IsSignalFound || !state.CanEdit || state.Round != round || state.Attempts != attempt
                || !ClaimRelayOperator(requester, slot) || !controller.TransmitCode(packed)) return false;
            if (slot == RelaySlot.RelayB_1) RelayB1Decoder = RelayBDecodeTelemetry.From(controller.Snapshot.Decoder);
            else RelayB2Decoder = RelayBDecodeTelemetry.From(controller.Snapshot.Decoder);
            HandleReplicatedStateChanged();
            return true;
        }

        private bool TryRelayAStabilizationAuthoritative(PlayerRef requester, RelaySlot slot, Vector3 controls, int action)
        {
            if ((slot != RelaySlot.RelayA_1 && slot != RelaySlot.RelayA_2)
                || !TryValidateRelayCommand(requester, slot, out var target)
                || GetRelayOperator(slot) != requester) return false;
            var controller = (RelayAController)target;
            bool accepted = action == 0 ? controller.SetControls(controls.x, controls.y, controls.z)
                : action == 1 ? controller.StartStabilization() : action == 2 && controller.EmergencyStop();
            if (!accepted) return false;
            CaptureRelayACircuitState(slot, controller);
            HandleReplicatedStateChanged();
            return true;
        }

        private bool TryApplyRelayBControlsAuthoritative(
            PlayerRef requester, RelaySlot slot, int channel, float frequency, float phase)
        {
            if (!IsRelayBSlot(slot) || channel < -1 || channel > 3
                || !float.IsFinite(frequency) || !float.IsFinite(phase)
                || !TryValidateRelayCommand(requester, slot, out var target)) return false;
            var controller = (RelayBController)target;
            if (controller.Simulation.IsSynchronizing && channel != controller.Snapshot.SelectedChannelIndex) return false;
            if(controller.Surge.Phase!=RelayBSurgePhase.Contained || !controller.Snapshot.Decoder.IsComplete)return false;
            if (!ClaimRelayOperator(requester, slot)) return false;
            var before = controller.Snapshot;
            if (before.SelectedChannelIndex >= 0 && channel != before.SelectedChannelIndex) return false;
            controller.ApplyAuthoritativeControls(channel, frequency, phase);
            var snapshot = controller.Snapshot;
            if (channel >= 0 && before.HasScanned && before.SelectedChannelIndex < 0
                && snapshot.SelectedChannelIndex < 0)
            {
                RerollRelayBFindAuthoritative(slot, controller, channel);
                HandleReplicatedStateChanged();
                return true;
            }
            if (slot == RelaySlot.RelayB_1)
            {
                RelayB1Channel = snapshot.SelectedChannelIndex;
                RelayB1Frequency = snapshot.CurrentFrequency;
                RelayB1Phase = snapshot.CurrentPhase;
            }
            else
            {
                RelayB2Channel = snapshot.SelectedChannelIndex;
                RelayB2Frequency = snapshot.CurrentFrequency;
                RelayB2Phase = snapshot.CurrentPhase;
            }
            HandleReplicatedStateChanged();
            return true;
        }

        private bool TrySetRelayBSlotAuthoritative(PlayerRef requester, RelaySlot slot, int slotIndex, RelayBModuleType module)
        {
            // Retired DSP commands cannot modify the decoder or unlock synchronization.
            return false;
        }


        private bool TryTestRelayBAuthoritative(PlayerRef requester, RelaySlot slot)
        {
            return false;
        }


        private bool TryRelayBActionAuthoritative(PlayerRef requester, RelaySlot slot, RelayBAction action)
        {
            if(action==RelayBAction.Scan)return false;
            if (!IsRelayBSlot(slot) || !TryValidateRelayCommand(requester, slot, out var target)) return false;
            var controller = (RelayBController)target;
            if (action == RelayBAction.StartSync
                && (controller.Snapshot.SelectedChannelIndex < 0
                    || !controller.Snapshot.HasScanned
                    || !controller.Simulation.IsSignalClean)) return false;
            if (!ClaimRelayOperator(requester, slot)) return false;
            switch (action)
            {
                case RelayBAction.Scan:
                    controller.ScanChannels();
                    if (slot == RelaySlot.RelayB_1) RelayB1Scanned = true;
                    else RelayB2Scanned = true;
                    break;
                case RelayBAction.StartSync:
                    SetRelayActiveState(slot, true);
                    controller.StartSynchronization();
                    break;
                default:
                    SetRelayActiveState(slot, false);
                    controller.CancelSynchronization();
                    break;
            }
            HandleReplicatedStateChanged();
            return true;
        }

        private bool TryStartSecurityHoldAuthoritative(PlayerRef requester)
        {
            if (!Object.HasStateAuthority || IsEnded || CurrentPhase != NetworkMatchPhase.Zone2Objective
                || !AreAllRelaysOnline || SecurityHoldCompleted
                || (Zone2Stage != Zone2MissionStage.SecurityHoldReady && Zone2Stage != Zone2MissionStage.SecurityHold)
                || !TryGetZone2Director(out var director)
                || director.SecurityTerminal == null
                || !TryValidateZone2Requester(requester, director.SecurityTerminal, director.SecurityTerminal.MaxInteractorDistance)) return false;

            if (HasSecurityHoldParticipant(requester)) return true;
            if (SecurityHoldParticipantCount >= 4) return false;

            SecurityHoldDurationSeconds = RemoteFixedBalanceSnapshot.GameplayValue("terminalHoldSeconds", director.SecurityTerminal.DownloadDurationSeconds);
            SecurityHoldAccumulatedSeconds = Mathf.Clamp(SecurityHoldAccumulatedSeconds, 0f, SecurityHoldDurationSeconds);
            for (int index = 0; index < 4; index++)
            {
                if (!GetSecurityHoldParticipant(index).IsNone) continue;
                SetSecurityHoldParticipant(index, requester);
                _securityHoldLeases[index] = TickTimer.CreateFromSeconds(Runner, 1.25f);
                EmitSecurityTerminalInteractionNoiseAuthoritative(requester, director.SecurityTerminal);
                break;
            }
            Zone2Stage = Zone2MissionStage.SecurityHold;
            HandleReplicatedStateChanged();
            return true;
        }

        private void EmitSecurityTerminalInteractionNoiseAuthoritative(
            PlayerRef actor,
            SecurityTerminalDownload terminal)
        {
            if (!actor.IsRealPlayer
                || terminal == null
                || IsObjectiveNoiseSilenced(terminal.transform.position)
                || MatchAuthorityRuntime.Instance == null
                || MatchAuthorityRuntime.Instance.MatchId == Guid.Empty)
            {
                return;
            }

            var authority = MatchAuthorityRuntime.Instance;
            var sequence = _securityHoldNoiseSequence == long.MaxValue
                ? 1
                : _securityHoldNoiseSequence + 1;
            var key = new RuntimeNoiseSourceOccurrenceKey(
                $"security-terminal:{authority.MatchId:D}",
                sequence);

            if (HostRuntimeNoiseService.EnsureExists(authority).TryAccept(
                    actor,
                    RuntimeNoiseType.INTERACTION,
                    key,
                    terminal.transform.position,
                    out _))
            {
                _securityHoldNoiseSequence = sequence;
            }
        }

        private void PauseSecurityHoldAuthoritative(PlayerRef requester)
        {
            if (Object == null
                || !Object.HasStateAuthority
                || IsEnded
                || CurrentPhase != NetworkMatchPhase.Zone2Objective
                || Zone2Stage != Zone2MissionStage.SecurityHold
                || !requester.IsRealPlayer)
            {
                return;
            }

            if (RemoveSecurityHoldParticipant(requester)) HandleReplicatedStateChanged();
        }

        private bool HasSecurityHoldParticipant(PlayerRef player)
        {
            if (!player.IsRealPlayer) return false;
            for (int index = 0; index < 4; index++)
                if (GetSecurityHoldParticipant(index) == player) return true;
            return false;
        }

        private void RefreshSecurityHoldAuthoritative(PlayerRef requester)
        {
            if (!Object.HasStateAuthority || Zone2Stage != Zone2MissionStage.SecurityHold) return;
            for (int index = 0; index < 4; index++)
            {
                if (GetSecurityHoldParticipant(index) != requester) continue;
                _securityHoldLeases[index] = TickTimer.CreateFromSeconds(Runner, 1.25f);
                return;
            }
        }

        private PlayerRef GetSecurityHoldParticipant(int index) => index switch
        {
            0 => SecurityHoldOperator,
            1 => SecurityHoldOperator2,
            2 => SecurityHoldOperator3,
            3 => SecurityHoldOperator4,
            _ => PlayerRef.None
        };

        private void SetSecurityHoldParticipant(int index, PlayerRef player)
        {
            if (player.IsNone) _securityHoldLeases[index] = TickTimer.None;
            switch (index)
            {
                case 0: SecurityHoldOperator = player; break;
                case 1: SecurityHoldOperator2 = player; break;
                case 2: SecurityHoldOperator3 = player; break;
                case 3: SecurityHoldOperator4 = player; break;
            }
        }

        private bool RemoveSecurityHoldParticipant(PlayerRef player)
        {
            if (!player.IsRealPlayer) return false;
            for (int index = 0; index < 4; index++)
            {
                if (GetSecurityHoldParticipant(index) != player) continue;
                SetSecurityHoldParticipant(index, PlayerRef.None);
                if (SecurityHoldParticipantCount == 0 && !SecurityHoldCompleted)
                    Zone2Stage = Zone2MissionStage.SecurityHoldReady;
                return true;
            }
            return false;
        }

        private void ClearSecurityHoldParticipants()
        {
            for (int index = 0; index < 4; index++)
                SetSecurityHoldParticipant(index, PlayerRef.None);
        }

        private void AdvanceSecurityHoldAuthoritative()
        {
            if (!IsSecurityHoldRunning) return;
            if (!TryGetZone2Director(out var director) || director.SecurityTerminal == null)
            {
                ClearSecurityHoldParticipants();
                Zone2Stage = Zone2MissionStage.SecurityHoldReady;
                HandleReplicatedStateChanged();
                return;
            }

            bool changed = false;
            for (int index = 0; index < 4; index++)
            {
                var player = GetSecurityHoldParticipant(index);
                if (player.IsNone || (!_securityHoldLeases[index].ExpiredOrNotRunning(Runner)
                    && TryValidateZone2Requester(player, director.SecurityTerminal,
                        director.SecurityTerminal.MaxInteractorDistance))) continue;
                SetSecurityHoldParticipant(index, PlayerRef.None);
                changed = true;
            }
            int participants = SecurityHoldParticipantCount;
            if (participants == 0)
            {
                Zone2Stage = Zone2MissionStage.SecurityHoldReady;
                HandleReplicatedStateChanged();
                return;
            }

            SecurityHoldAccumulatedSeconds = Mathf.Min(SecurityHoldDurationSeconds,
                SecurityHoldAccumulatedSeconds + Runner.DeltaTime * SecurityHoldWorkRate(participants));
            if (SecurityHoldAccumulatedSeconds >= SecurityHoldDurationSeconds)
                CompleteSecurityHoldAuthoritative();
            else if (changed) HandleReplicatedStateChanged();
        }

        public static float SecurityHoldWorkRate(int participants) => participants switch
        {
            1 => 1f,
            2 => 1.2f,
            3 => 1.5f,
            4 => 2f,
            _ => 0f
        };

        private bool CompleteSecurityHoldAuthoritative()
        {
            if (!Object.HasStateAuthority || IsEnded || CurrentPhase != NetworkMatchPhase.Zone2Objective
                || !AreAllRelaysOnline || Zone2Stage != Zone2MissionStage.SecurityHold || SecurityHoldCompleted
                || SecurityHoldDurationSeconds <= 0f
                || SecurityHoldAccumulatedSeconds < SecurityHoldDurationSeconds) return false;

            SecurityHoldCompleted = true;
            for (int index = 0; index < 4; index++)
                MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(GetSecurityHoldParticipant(index));
            PowerAuthorizationAvailable = true;
            SecurityHoldAccumulatedSeconds = SecurityHoldDurationSeconds;
            RelayRepairWindowTimer = TickTimer.None;
            RelayRepairResetNoticeTimer = TickTimer.None;
            ClearSecurityHoldParticipants();
            if (string.IsNullOrEmpty(_serverGeneratedAuthCode))
            {
                _serverGeneratedAuthCode = UnityEngine.Random.Range(0, 10000).ToString("D4");
            }
            PowerAuthorizationCode = _serverGeneratedAuthCode;
            Zone2Stage = Zone2MissionStage.AuthorizationCodeGranted;
            HandleReplicatedStateChanged();
            return true;
        }

        private bool TrySubmitZoneAccessCodeAuthoritative(
            PlayerRef requester, int panelIndex, string code, out Zone2NetworkCommandResult result)
        {
            result = Zone2NetworkCommandResult.InvalidStage;
            if (!Object.HasStateAuthority || IsEnded || CurrentPhase != NetworkMatchPhase.Zone2Objective
                || !SecurityHoldCompleted || !PowerAuthorizationAvailable
                || Zone2Stage != Zone2MissionStage.AuthorizationCodeGranted)
            {
                return false;
            }
            if (ZoneDoorsUnlocked)
            {
                result = Zone2NetworkCommandResult.AlreadyComplete;
                return false;
            }
            if (!TryGetDistributionPanelTarget(panelIndex, out var panel))
            {
                result = Zone2NetworkCommandResult.InvalidTarget;
                return false;
            }
            result = ValidateZone2Requester(requester, panel, _zone2InteractionDistance);
            if (result != Zone2NetworkCommandResult.Accepted)
            {
                return false;
            }
            if (IsZoneAccessCooldownActive)
            {
                result = Zone2NetworkCommandResult.Cooldown;
                return false;
            }
            if (string.IsNullOrEmpty(code) || code.Length != 4 || code != _serverGeneratedAuthCode)
            {
                ZoneAccessFailureCount++;
                bool startedCooldown = false;

                if (ZoneAccessFailureCount >= Mathf.Max(1, _zoneAccessFailuresBeforeCooldown))
                {
                    ZoneAccessFailureCount = 0;
                    ZoneAccessCooldown = TickTimer.CreateFromSeconds(Runner, Mathf.Max(0.1f, _zoneAccessCooldownSeconds));
                    startedCooldown = true;
                }

                result = startedCooldown
                    ? Zone2NetworkCommandResult.Cooldown
                    : Zone2NetworkCommandResult.InvalidCode;

                HandleReplicatedStateChanged();
                return false;
            }
            if (!NetworkMatchStateRules.CanAdvance(
                    Status, CurrentPhase, NetworkMatchPhase.Zone2Objective, NetworkMatchPhase.Zone3FindFrigate)) return false;

            var accepted = TryAdvancePhase(NetworkMatchPhase.Zone2Objective,
                NetworkMatchPhase.Zone3FindFrigate, "ZONE2_OBJECTIVE", () =>
                {
                    ZoneAccessFailureCount = 0;
                    ZoneAccessCooldown = TickTimer.None;
                    ZoneDoorsUnlocked = true;
                    PowerPuzzleCompleted = true;
                    RestoreMainPowerCompleted = true;
                    Zone2Stage = Zone2MissionStage.Zone2Completed;
                    MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(requester);
                });
            if (accepted) result = Zone2NetworkCommandResult.Accepted;
            return accepted;
        }

        private enum RelayBAction { Scan, StartSync, CancelSync }

        public void RequestZone3Push(bool active)
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var requester)) SetZone3PushAuthoritative(requester, active);
            }
            else RpcZone3Push(active);
        }

        public void ReleaseZone3PushAuthoritative(PlayerRef actor)
        {
            if (HasValidNetworkObject() && Object.HasStateAuthority)
                SetZone3PushAuthoritative(actor, false);
        }

        public void RequestZone3ConvoyRouteChoice(Zone3ConvoyRoutePoint nextPoint)
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var requester))
                    TrySelectZone3ConvoyRouteAuthoritative(requester, nextPoint);
            }
            else RpcZone3ConvoyRouteChoice((int)nextPoint);
        }

        public void RequestZone3ConvoyRefuel()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var requester))
                    TryRefuelZone3ConvoyAuthoritative(requester);
            }
            else RpcZone3ConvoyRefuel();
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD || UNITY_STANDALONE_WIN
        private bool DebugSkipToZone3(PlayerRef actor)
        {
#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
            if (MatchAuthorityRuntime.Instance?.CanUseReleaseMatchCheats != true) return false;
#endif
            if (!HasValidNetworkObject() || !Object.HasStateAuthority || IsEnded) return false;
            if (CurrentPhase != NetworkMatchPhase.CoreObjective
                && CurrentPhase != NetworkMatchPhase.Zone2Objective) return false;

#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
            MatchAuthorityRuntime.Instance.MarkPhase8DebugEvidenceInvalid(actor, "DEBUG_SKIP_ZONE2");
#endif
            ResetZone2AuthoritativeState();
            SecurityTerminalDiscovered = true;
            SecurityHoldCompleted = true;
            PowerAuthorizationAvailable = true;
            ZoneDoorsUnlocked = true;
            PowerPuzzleCompleted = true;
            RestoreMainPowerCompleted = true;
            Zone2Stage = Zone2MissionStage.Zone2Completed;
            Zone3Pusher = PlayerRef.None;
            Zone3ChargeOperator = PlayerRef.None;
            Zone3ChargeDurationSeconds = 0f;
            Zone3ChargeAccumulatedSeconds = 0f;
            _zone3ChargeLease = TickTimer.None;
            _zone3ChargeNoiseTimer = TickTimer.None;
            _zone3ChargeNoiseSequence = 0;
            CurrentPhase = NetworkMatchPhase.Zone3FindFrigate;
            LastActor = actor;
            MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(actor);
            AdvancePhaseOrdinal();
            TeleportGameplayPlayersAuthoritative(
                NetworkMatchPhase.Zone3FindFrigate);
            HandleReplicatedStateChanged();
            RuntimeLog.Log(RuntimeLogCategory.MatchState, "[MatchState] Debug skipped to Zone3FindFrigate.");
            return true;
        }

        private bool DebugSkipToZone2(PlayerRef actor)
        {
#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
            if (MatchAuthorityRuntime.Instance?.CanUseReleaseMatchCheats != true) return false;
#endif
            if (!HasValidNetworkObject()
                || !Object.HasStateAuthority
                || IsEnded)
            {
                return false;
            }

            if (CurrentPhase != NetworkMatchPhase.CoreObjective) return false;

#if !UNITY_EDITOR && !DEVELOPMENT_BUILD
            MatchAuthorityRuntime.Instance.MarkPhase8DebugEvidenceInvalid(actor, "DEBUG_SKIP_ZONE1");
#endif
            var debugSkipStartedAt = Time.realtimeSinceStartup;

            var flooded = FloodedMapMission.Instance;
            if (flooded != null)
            {
                if (!flooded.TryGetDebugMissionPose(NetworkMatchPhase.Zone2Objective, 0,
                        out _, out _)) return false;

                var boxes = FindObjectsByType<NetworkSectorBox>(FindObjectsInactive.Exclude);
                if (boxes.Length == 0) return false;
                foreach (var box in boxes)
                    box.DebugCompleteCoreSlotsAuthoritative();
            }

            ResetZone2AuthoritativeState();

            if (!InitializeZone2RelayRuntimeAuthoritative())
                return false;

            var relayReadyAt = Time.realtimeSinceStartup;

            Zone2Stage = Zone2MissionStage.FindSecurityTerminal;

            if (!TryAdvancePhase(
                    NetworkMatchPhase.CoreObjective,
                    NetworkMatchPhase.Zone2Objective,
                    "DEBUG_SKIP_ZONE1", () =>
                    {
                        MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(actor);
                        TeleportGameplayPlayersAuthoritative(NetworkMatchPhase.Zone2Objective);
                    }))
            {
                return false;
            }

            RuntimeLog.Log(
                RuntimeLogCategory.MatchState,
                "[MatchState] Debug skipped to Zone2Objective.");
            Debug.Log($"[Zone2DebugSkip] relayInit={(relayReadyAt - debugSkipStartedAt) * 1000f:F1}ms phaseAndTeleport={(Time.realtimeSinceStartup - relayReadyAt) * 1000f:F1}ms");

            return true;
        }

        public void RequestDebugSkipToZone2() => RequestDebugSkip(false);

        public void RequestDebugSkipToZone3() => RequestDebugSkip(true);

        private void RequestDebugSkip(bool toZone3)
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var actor)) TryDebugSkip(actor, toZone3);
            }
            else RpcDebugSkip(toZone3);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcDebugSkip(bool toZone3, RpcInfo info = default) => TryDebugSkip(info.Source, toZone3);

        private void TryDebugSkip(PlayerRef actor, bool toZone3)
        {
            if (!TryResolveActivePlayer(actor, out _)) return;
            if (toZone3) DebugSkipToZone3(actor);
            else DebugSkipToZone2(actor);
        }

#endif

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcZone3Push(bool active, RpcInfo info = default) =>
            SetZone3PushAuthoritative(info.Source, active);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcZone3ConvoyRouteChoice(int nextPoint, RpcInfo info = default)
        {
            if (!System.Enum.IsDefined(typeof(Zone3ConvoyRoutePoint), nextPoint)) return;
            TrySelectZone3ConvoyRouteAuthoritative(info.Source, (Zone3ConvoyRoutePoint)nextPoint);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcZone3ConvoyRefuel(RpcInfo info = default) =>
            TryRefuelZone3ConvoyAuthoritative(info.Source);

        private void SetZone3PushAuthoritative(PlayerRef actor, bool active)
        {
            var zone3 = Zone3MissionDirector.Instance;
            if (!Object.HasStateAuthority || zone3 == null) return;
            if (!active)
            {
                zone3.StopAuthoritativePush(actor);
                if (Zone3Pusher == actor) Zone3Pusher = PlayerRef.None;
                return;
            }
            if ((CurrentPhase != NetworkMatchPhase.Zone3FindFrigate
                 && CurrentPhase != NetworkMatchPhase.Zone3PushFrigate)
                || !TryResolveActivePlayer(actor, out var lifeState)
                || Vector3.Distance(lifeState.transform.position, zone3.FrigatePosition) > zone3.PushInteractionDistance)
                return;

            if (CurrentPhase == NetworkMatchPhase.Zone3FindFrigate)
            {
                TryAdvancePhase(NetworkMatchPhase.Zone3FindFrigate,
                    NetworkMatchPhase.Zone3PushFrigate, "ZONE3_FIND_FRIGATE", () =>
                    {
                        if (!TryResolveActivePlayer(actor, out var currentLife)
                            || Vector3.Distance(currentLife.transform.position,
                                zone3.FrigatePosition) > zone3.PushInteractionDistance) return;
                        zone3.StartAuthoritativePush(actor, currentLife.gameObject);
                        MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(actor);
                        Zone3Pusher = actor;
                    });
                return;
            }
            zone3.StartAuthoritativePush(actor, lifeState.gameObject);
            Zone3Pusher = actor;
        }

        private bool IsZone3PusherValid(PlayerRef actor) =>
            actor.IsRealPlayer && TryResolveActivePlayer(actor, out _);

        public void UpdateZone3FrigatePoseAuthoritative(Vector3 position, Quaternion rotation)
        {
            if (!HasValidNetworkObject() || !Object.HasStateAuthority) return;
            Zone3FrigatePosition = position;
            Zone3FrigateRotation = rotation;
        }

        private bool TrySelectZone3ConvoyRouteAuthoritative(PlayerRef actor, Zone3ConvoyRoutePoint nextPoint)
        {
            var zone3 = Zone3MissionDirector.Instance;
            if (!Object.HasStateAuthority
                || IsEnded
                || CurrentPhase != NetworkMatchPhase.Zone3PushFrigate
                || zone3?.Convoy == null
                || !TryResolveActivePlayer(actor, out var lifeState)
                || !zone3.Convoy.CanSelectRoute(lifeState.gameObject, nextPoint))
            {
                return false;
            }

            bool selected = zone3.SelectConvoyRoute(nextPoint);
            if (selected) HandleReplicatedStateChanged();
            return selected;
        }

        private bool TryRefuelZone3ConvoyAuthoritative(PlayerRef actor)
        {
            var zone3 = Zone3MissionDirector.Instance;
            if (!Object.HasStateAuthority
                || IsEnded
                || CurrentPhase != NetworkMatchPhase.Zone3PushFrigate
                || zone3?.Convoy == null
                || !zone3.Convoy.IsFuelEmpty
                || (Zone3RefuelOperator.IsRealPlayer && Zone3RefuelOperator != actor)
                || !TryResolveActivePlayer(actor, out var lifeState)
                || zone3.Convoy.GetComponentInChildren<Zone3FuelPort>()?.CanInteract(lifeState.gameObject) != true)
            {
                return false;
            }

            if (Zone3RefuelOperator == actor) return true;
            Zone3RefuelOperator = actor;
            Zone3RefuelTimer = TickTimer.CreateFromSeconds(Runner,
                RemoteGameplayValue(RemoteGameplayPresentation.RefuelSeconds, Zone3FuelRules.InsertDurationSeconds));
            _zone3RefuelLease = TickTimer.CreateFromSeconds(Runner, 0.75f);
            HandleReplicatedStateChanged();
            return true;
        }

        private void PublishZone3ConvoyState(Zone3ConvoyController convoy)
        {
            if (convoy == null) return;
            Zone3ConvoyInitialized = convoy.IsInitialized;
            Zone3FuelPointsRemaining = convoy.FuelPointsRemaining;
            Zone3ConvoyCurrentPoint = (int)convoy.CurrentPoint;
            Zone3ConvoyTargetPoint = (int)convoy.TargetPoint;
            Zone3ConvoyRouteLocked = convoy.RouteLocked;
            Zone3ConvoyWaitingForRoute = convoy.IsWaitingForRouteChoice;
        }

        public void RequestCancelZone3Refuel()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority) CancelZone3RefuelAuthoritative(Runner.LocalPlayer);
            else RpcCancelZone3Refuel();
        }

        public void RequestRefreshZone3Refuel()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority) RefreshZone3RefuelAuthoritative(Runner.LocalPlayer);
            else RpcRefreshZone3Refuel();
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcCancelZone3Refuel(RpcInfo info = default) => CancelZone3RefuelAuthoritative(info.Source);
        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRefreshZone3Refuel(RpcInfo info = default) => RefreshZone3RefuelAuthoritative(info.Source);

        private void CancelZone3RefuelAuthoritative(PlayerRef actor)
        {
            if (Zone3RefuelOperator != actor) return;
            Zone3RefuelOperator = PlayerRef.None;
            Zone3RefuelTimer = TickTimer.None;
            _zone3RefuelLease = TickTimer.None;
        }

        private void RefreshZone3RefuelAuthoritative(PlayerRef actor)
        {
            if (Zone3RefuelOperator == actor && actor.IsRealPlayer)
                _zone3RefuelLease = TickTimer.CreateFromSeconds(Runner, 0.75f);
        }

        private void AdvanceZone3RefuelAuthoritative()
        {
            if (!Zone3RefuelOperator.IsRealPlayer) return;
            var actor = Zone3RefuelOperator;
            var zone3 = Zone3MissionDirector.Instance;
            var port = zone3?.Convoy?.GetComponentInChildren<Zone3FuelPort>();
            if (CurrentPhase != NetworkMatchPhase.Zone3PushFrigate
                || _zone3RefuelLease.ExpiredOrNotRunning(Runner)
                || !TryResolveActivePlayer(actor, out var life) || port == null
                || !port.CanInteract(life.gameObject))
            {
                CancelZone3RefuelAuthoritative(actor);
                return;
            }
            if (!Zone3RefuelTimer.Expired(Runner)) return;
            var cell = Zone3FuelCell.FindCarried(life.gameObject);
            if (cell != null && cell.ConsumeAuthoritative(life.gameObject))
            {
                zone3.Convoy.Refuel();
                PublishZone3ConvoyState(zone3.Convoy);
                MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(actor);
                EmitZone3RefuelNoiseAuthoritative(actor, port.transform.position);
            }
            CancelZone3RefuelAuthoritative(actor);
            HandleReplicatedStateChanged();
        }

        private void EmitZone3RefuelNoiseAuthoritative(PlayerRef actor, Vector3 position)
        {
            var authority = MatchAuthorityRuntime.Instance;
            if (authority == null || authority.MatchId == Guid.Empty) return;
            long sequence = _zone3RefuelNoiseSequence == long.MaxValue ? 1 : _zone3RefuelNoiseSequence + 1;
            var key = new RuntimeNoiseSourceOccurrenceKey($"zone3-fuel-insert:{authority.MatchId:D}", sequence);
            if (HostRuntimeNoiseService.EnsureExists(authority).TryAccept(actor,
                    RuntimeNoiseType.POWER_SURGE, key, position, out _))
                _zone3RefuelNoiseSequence = sequence;
        }

        public bool RequestStartZone3Charge()
        {
            if (!HasValidNetworkObject()) return false;
            if (Object.HasStateAuthority)
            {
                return TryGetLocalRequester(out var requester)
                    && TryStartZone3ChargeAuthoritative(requester);
            }
            RpcStartZone3Charge();
            return true;
        }

        public void RequestCancelZone3Charge()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var requester)) CancelZone3ChargeAuthoritative(requester);
            }
            else RpcCancelZone3Charge();
        }

        public void RequestRefreshZone3Charge()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var requester)) RefreshZone3ChargeAuthoritative(requester);
            }
            else RpcRefreshZone3Charge();
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcStartZone3Charge(RpcInfo info = default) =>
            TryStartZone3ChargeAuthoritative(info.Source);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcCancelZone3Charge(RpcInfo info = default) =>
            CancelZone3ChargeAuthoritative(info.Source);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcRefreshZone3Charge(RpcInfo info = default) =>
            RefreshZone3ChargeAuthoritative(info.Source);

        private bool TryStartZone3ChargeAuthoritative(PlayerRef actor)
        {
            var zone3 = Zone3MissionDirector.Instance;
            if (!Object.HasStateAuthority || IsEnded
                || CurrentPhase != NetworkMatchPhase.Zone3PushFrigate
                || zone3?.ChargeStation == null || !zone3.IsFrigateAtDestination
                || (!Zone3ChargeOperator.IsNone && Zone3ChargeOperator != actor)
                || !TryResolveActivePlayer(actor, out var lifeState)
                || !zone3.IsPlayerNearCharge(lifeState.transform.position)) return false;

            Zone3ChargeDurationSeconds = zone3.ChargeStation.ChargeDurationSeconds;
            Zone3ChargeOperator = actor;
            _zone3ChargeLease = TickTimer.CreateFromSeconds(Runner, 1.25f);
            HandleReplicatedStateChanged();
            return true;
        }

        private void CancelZone3ChargeAuthoritative(PlayerRef actor)
        {
            if (Zone3ChargeOperator != actor) return;
            Zone3ChargeOperator = PlayerRef.None;
            _zone3ChargeLease = TickTimer.None;
            _zone3ChargeNoiseTimer = TickTimer.None;
            HandleReplicatedStateChanged();
        }

        private void RefreshZone3ChargeAuthoritative(PlayerRef actor)
        {
            if (Zone3ChargeOperator != actor || CurrentPhase != NetworkMatchPhase.Zone3PushFrigate)
                return;
            _zone3ChargeLease = TickTimer.CreateFromSeconds(Runner, 1.25f);
        }

        private void AdvanceZone3ChargeAuthoritative()
        {
            var zone3 = Zone3MissionDirector.Instance;
            if (zone3?.ChargeStation == null) return;
            if (Zone3ChargeOperator.IsRealPlayer
                && (_zone3ChargeLease.ExpiredOrNotRunning(Runner)
                    || !zone3.IsFrigateAtDestination
                    || !TryResolveActivePlayer(Zone3ChargeOperator, out var lifeState)
                    || !zone3.IsPlayerNearCharge(lifeState.transform.position)))
                CancelZone3ChargeAuthoritative(Zone3ChargeOperator);

            if (!Zone3ChargeOperator.IsRealPlayer)
            {
                _zone3ChargeNoiseTimer = TickTimer.None;
                Zone3ChargeAccumulatedSeconds = Mathf.Max(0f, Zone3ChargeAccumulatedSeconds
                    - Runner.DeltaTime * zone3.ChargeStation.DecaySecondsPerSecond);
                return;
            }

            Zone3ChargeAccumulatedSeconds = Mathf.Min(Zone3ChargeDurationSeconds,
                Zone3ChargeAccumulatedSeconds + Runner.DeltaTime);
            EmitObjectiveNoisePulse(RuntimeNoiseType.CHARGE_TRANSFER, Zone3ChargeOperator,
                zone3.ChargeStation.transform.position, "zone3-charge",
                ref _zone3ChargeNoiseTimer, ref _zone3ChargeNoiseSequence);
            if (Zone3ChargeAccumulatedSeconds >= Zone3ChargeDurationSeconds)
                TryCompleteZone3Authoritative(Zone3ChargeOperator);
        }

        private bool TryCompleteZone3Authoritative(PlayerRef actor)
        {
            var zone3 = Zone3MissionDirector.Instance;
            if (!Object.HasStateAuthority || zone3 == null || !zone3.IsFrigateAtDestination
                || Zone3ChargeOperator != actor || Zone3ChargeDurationSeconds <= 0f
                || Zone3ChargeAccumulatedSeconds < Zone3ChargeDurationSeconds
                || !TryResolveActivePlayer(actor, out var lifeState)
                || !zone3.IsPlayerNearCharge(lifeState.transform.position)) return false;
            return TryAdvancePhase(NetworkMatchPhase.Zone3PushFrigate,
                NetworkMatchPhase.FinalHunt, "ZONE3_CHARGE_ACTIVATED", () =>
                {
                    MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(actor);
                    EmitZone3PowerSurgeNoiseAuthoritative(actor,
                        zone3.ChargeStation.transform.position);
                    zone3.StopAllAuthoritativePushers();
                    Zone3Pusher = PlayerRef.None;
                    Zone3ChargeOperator = PlayerRef.None;
                    _zone3ChargeLease = TickTimer.None;
                    _zone3ChargeNoiseTimer = TickTimer.None;
                    StartEscapeDeadlineIfNeededAuthoritative("ZONE3_POWER_TRANSFER");
                });
        }

        private void StartEscapeDeadlineIfNeededAuthoritative(string reason)
        {
            if (!Object.HasStateAuthority || EscapeTimer.IsRunning) return;
            float duration = reason == "ZONE3_POWER_TRANSFER"
                ? Mathf.Max(MinimumPowerTransferEscapeDurationSeconds, CurrentScenarioEscapeDoorTimerSeconds)
                : CurrentScenarioEscapeDoorTimerSeconds;
            EscapeTimer = TickTimer.CreateFromSeconds(Runner, duration);
            EscapeDurationSeconds = duration;
            HandleReplicatedStateChanged();
            RuntimeLog.Log(
                RuntimeLogCategory.MatchState,
                $"[MatchState] Escape deadline started by {reason}; duration={duration:0.##}s.");
        }

        public void RequestZone3Exit()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var requester)) TryZone3ExitAuthoritative(requester);
            }
            else RpcZone3Exit();
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcZone3Exit(RpcInfo info = default) => TryZone3ExitAuthoritative(info.Source);

        private bool TryZone3ExitAuthoritative(PlayerRef actor)
        {
            var zone3 = Zone3MissionDirector.Instance;
            if (!Object.HasStateAuthority || zone3 == null
                || (CurrentPhase != NetworkMatchPhase.FinalHunt
                    && CurrentPhase != NetworkMatchPhase.Escape)
                || !TryResolveActivePlayer(actor, out var lifeState)
                || Vector3.Distance(lifeState.transform.position, zone3.ExitPosition) > zone3.ExitInteractionDistance)
                return false;

            return CommitPlayerEscapedAuthoritative(actor, fromDoorexit: true);
        }

        public bool TryEnterEscape(NetworkId doorId, PlayerRef actor)
        {
            if (!Object.HasStateAuthority
                || IsEnded
                || Zone3MissionDirector.IsSciFiSceneLoaded
                || doorId != EscapeDoorId
                || !TryResolveActivePlayer(actor, out _))
            {
                return false;
            }
            return TryAdvancePhase(
                    NetworkMatchPhase.FinalHunt,
                    NetworkMatchPhase.Escape,
                    "FINAL_HUNT", () =>
                    {
                        if (!TryResolveActivePlayer(actor, out _)) return;
                        LastActor = actor;
                        StartEscapeDeadlineIfNeededAuthoritative("LEGACY_ESCAPE_DOOR");
                        HandleReplicatedStateChanged();
                        RuntimeLog.Log(RuntimeLogCategory.MatchState,
                            $"[MatchState] Escape started by {actor}; remaining={EscapeRemainingSeconds:0.##}s.");
                    });
        }

        public bool TryCommitPlayerEscaped(PlayerRef player)
        {
            // SciFi exits are committed only by the validated Doorexit interaction.
            if (Zone3MissionDirector.IsSciFiSceneLoaded) return false;
            return CommitPlayerEscapedAuthoritative(player);
        }

        private bool CommitPlayerEscapedAuthoritative(PlayerRef player, bool fromDoorexit = false)
        {
            var zone3 = Zone3MissionDirector.Instance;
            if (!Object.HasStateAuthority
                || IsEnded
                || !TryResolveActivePlayer(player, out var lifeState))
            {
                return false;
            }

            if (fromDoorexit)
            {
                if (CurrentPhase != NetworkMatchPhase.FinalHunt
                    && CurrentPhase != NetworkMatchPhase.Escape)
                {
                    return false;
                }
            }
            else if (CurrentPhase != NetworkMatchPhase.Escape)
            {
                return false;
            }

            if (zone3 != null && Vector3.Distance(lifeState.transform.position,
                    zone3.ExitPosition) > zone3.ExitInteractionDistance)
            {
                return false;
            }

            if (fromDoorexit
                && CurrentPhase == NetworkMatchPhase.FinalHunt)
            {
                return TryAdvancePhase(NetworkMatchPhase.FinalHunt,
                    NetworkMatchPhase.Escape, "FINAL_HUNT", () =>
                    {
                        if (TryResolveActivePlayer(player, out var currentLife))
                            CommitEscapedAfterBoundary(player, currentLife);
                    });
            }
            return CommitEscapedAfterBoundary(player, lifeState);
        }

        private bool CommitEscapedAfterBoundary(PlayerRef player,
            NetworkPlayerLifeState lifeState)
        {
            LastActor = player;
            if (!lifeState.TryEscape()) return false;
            MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(player);
            CountFinalPlayers(out var escapedCount, out _, out _, out _, out var ableToExitCount);
            if (ableToExitCount == 0 && escapedCount > 0)
                TryEndMatch(NetworkMatchResult.Win, NetworkMatchEndReason.PlayerEscaped, player);
            return true;
        }

        private static Transform ResolveZoneTeleportTarget(NetworkMatchPhase phase)
        {
            if (phase == NetworkMatchPhase.Zone2Objective)
            {
                return FindAnyObjectByType<StalkerZone2EntryTrigger>()?.transform;
            }

            return null;
        }

        private void TeleportGameplayPlayersAuthoritative(NetworkMatchPhase phase)
        {
            if (!Object.HasStateAuthority || Runner == null)
                return;

            Vector3 targetPosition;
            Quaternion targetRotation;

            var flooded = FloodedMapMission.Instance;
            if (flooded != null)
            {
                if (!flooded.TryGetDebugMissionPose(phase, 0, out targetPosition, out targetRotation))
                {
                    Debug.LogWarning($"[MatchState] No walkable debug destination near Flooded mission step {phase}; player positions unchanged.");
                    return;
                }
            }
            else if (phase == NetworkMatchPhase.Zone3FindFrigate)
            {
                targetPosition = new Vector3(88.66215f, 2.080028f, -399.027f);
                targetRotation = Quaternion.Euler(0f, -159.24f, 0f);
            }
            else
            {
                Transform target = ResolveZoneTeleportTarget(phase);
                if (target == null)
                {
                    Debug.LogWarning($"[MatchState] Missing teleport target for {phase}.");
                    return;
                }

                targetPosition = target.position;
                targetRotation = target.rotation;
            }

            int index = 0;

            foreach (PlayerRef player in Runner.ActivePlayers)
            {
                if (!Runner.TryGetPlayerObject(player, out var playerObject)
                    || playerObject == null
                    || !playerObject.TryGetComponent<LobbyPlayerState>(out var lobbyState)
                    || !lobbyState.IsGameplayPlayer
                    || !playerObject.TryGetComponent<NetworkPlayerMovement>(out var movement))
                {
                    continue;
                }

                float side = index % 2 == 0 ? -0.8f : 0.8f;
                float back = index / 2 * 1.2f;

                Vector3 position =
                    targetPosition
                    + targetRotation * Vector3.right * side
                    - targetRotation * Vector3.forward * back;

                if (flooded != null && !flooded.TryGetDebugMissionPose(phase, index, out position, out targetRotation))
                {
                    index++;
                    continue;
                }

                movement.TeleportAuthoritative(position, targetRotation);
                index++;
            }
        }

        private static bool IsZoneBoundary(NetworkMatchPhase previous, NetworkMatchPhase next)
        {
            return previous == NetworkMatchPhase.CoreObjective
                       && next == NetworkMatchPhase.Zone2Objective
                   || previous == NetworkMatchPhase.Zone2Objective
                       && next == NetworkMatchPhase.Zone3FindFrigate
                   || previous == NetworkMatchPhase.Zone2Objective
                       && next == NetworkMatchPhase.FinalHunt;
        }

        private void RefreshAEDv2ReviveBonusesAuthoritative()
        {
            if (Runner == null || Object == null || !Object.HasStateAuthority)
                return;
            foreach (var player in Runner.ActivePlayers)
            {
                if (Runner.TryGetPlayerObject(player, out var playerObject) &&
                    playerObject != null &&
                    playerObject.TryGetComponent<NetworkPlayerLifeState>(out var lifeState))
                    lifeState.RefreshAEDv2ReviveBonusAuthoritative();
            }
        }

        private void ResetPlayerReviveBudgetsAuthoritative()
        {
            if (Runner == null)
            {
                return;
            }

            foreach (var player in Runner.ActivePlayers)
            {
                if (!Runner.TryGetPlayerObject(player, out var playerObject)
                    || playerObject == null)
                {
                    continue;
                }

                if (!playerObject.TryGetComponent<LobbyPlayerState>(out var lobbyState)
                    || !lobbyState.IsGameplayPlayer)
                {
                    continue;
                }

                if (playerObject.TryGetComponent<NetworkPlayerLifeState>(out var lifeState))
                {
                    lifeState.ResetZoneReviveBudgetAuthoritative();
                }
            }
        }

        private bool TryAdvancePhase(
            NetworkMatchPhase expected,
            NetworkMatchPhase next,
            string completedPhase,
            Action afterTransition = null)
        {
            if (!IsGameplayReleased) return false;
            if (!Object.HasStateAuthority
                || !NetworkMatchStateRules.CanAdvance(Status, CurrentPhase, expected, next))
            {
                return false;
            }

            var runtime = MatchAuthorityRuntime.Instance;
            var settings = ScenarioConfigAuthorityRuntime.Instance?.RuntimeSettings;
            if (NetworkMatchStateRules.CanApplyAEDv2Gameplay(settings?.PacingV02GameplayEnabled == true,
                runtime?.RequestedScenarioResolutionMode ?? ScenarioResolutionMode.Fixed, runtime?.Difficulty ?? MatchDifficulty.Normal))
            {
                if (_v02BoundaryPending) return true;
                var match = runtime.MatchId;
                _v02BoundaryPending = true; _v02BoundaryTarget = PhaseName(next);
                Action continuation = () =>
                {
                    _v02BoundaryPending = false; _v02BoundaryTarget = null;
                    if (runtime == null || runtime.MatchId != match || Object == null || !Object.IsValid || !Object.HasStateAuthority ||
                        Status != NetworkMatchStatus.Running || CurrentPhase != expected) return;
                    RecordCompletedPhase(runtime, completedPhase, expected);
                    CompletePhaseTransition(expected, next, runtime, afterTransition);
                };
                if (!runtime.BeginV02Boundary(this, PhaseName(next), continuation)) continuation();
                return true;
            }
            var gameplayEnabled = NetworkMatchStateRules.CanApplyAEDv2Gameplay(
                settings?.ExtendedPolicyGameplayEnabled == true,
                runtime?.RequestedScenarioResolutionMode ?? ScenarioResolutionMode.Fixed,
                runtime?.Difficulty ?? MatchDifficulty.Normal);
            if (!gameplayEnabled)
            {
                RecordCompletedPhase(runtime, completedPhase, expected);
                CompletePhaseTransition(expected, next, runtime, afterTransition);
                EvaluateAEDv2BoundaryShadow(runtime, next);
                return true;
            }

            if (runtime == null || !runtime.TryGetMatchId(out var matchId)) return false;
            var nextOrdinal = PhaseOrdinal + 1;
            if (nextOrdinal == 0) nextOrdinal = 1;
            if (_aedv2Boundary.IsTransaction(matchId, expected.ToString(),
                    next.ToString(), nextOrdinal))
                return true;
            if (_aedv2Boundary.State == AEDv2BoundaryState.AwaitingReceipt
                || _aedv2Boundary.State == AEDv2BoundaryState.PendingBackend
                || _aedv2Boundary.State == AEDv2BoundaryState.Approved)
            {
                if (_aedv2Boundary.State != AEDv2BoundaryState.AwaitingReceipt)
                    return false;
                RecordCompletedPhase(runtime, completedPhase, expected);
                CompletePhaseTransition(expected, next, runtime, afterTransition);
                return true;
            }

            RecordCompletedPhase(runtime, completedPhase, expected);
            var evidence = runtime.LastFrozenAEDv2Evidence;
            AEDv2E2ELog.State("EVIDENCE_FROZEN");
            if (evidence == null
                || !AEDPhase8OrdinalContractV1.TryCreate(
                    evidence.PhaseOrdinal,
                    PhaseOrdinal,
                    out var ordinalContext)
                || ordinalContext.BackendDecisionOrdinal != nextOrdinal)
            {
                _aedv2Boundary.Hold("P8_PHASE_ORDINAL_MISMATCH");
                CompletePhaseTransition(expected, next, runtime, afterTransition);
                return true;
            }
            var previous = AEDv2Authority.TryGetApplied(matchId,
                out var applied, out _) ? applied : AEDv2Plan.Normal();
            var point = next == NetworkMatchPhase.FinalHunt
                ? ScenarioDecisionPoint.FinalHuntSetup
                : ScenarioDecisionPoint.AllowedPhaseBoundary;
            var safe = IsAEDv2BoundarySafe();
            var rosterSafety = AEDv2RosterSafety.FromEvidence(
                runtime.AEDv2BoundUserIds,
                runtime.LastFrozenAEDv2PlayerEvidence);
            var stalkerDiag = FindAnyObjectByType<
                EchoProtocol.AI.Stalker.Networking.StalkerFusionRuntime>();
            var stalkerUnsafe = stalkerDiag == null
                || stalkerDiag.ReplicatedSpecialPhaseValue != 0
                || stalkerDiag.ReplicatedState == EchoProtocol.AI.Stalker.StalkerState.CHASE
                || stalkerDiag.ReplicatedState == EchoProtocol.AI.Stalker.StalkerState.ATTACK
                || stalkerDiag.ReplicatedState == EchoProtocol.AI.Stalker.StalkerState.RECOVER;

            var playerUnsafe = false;
            foreach (var player in Runner.ActivePlayers)
            {
                if (Runner.TryGetPlayerObject(player, out var playerObject)
                    && playerObject.TryGetComponent<NetworkPlayerLifeState>(out var life)
                    && (life.IsDowned || life.IsReviveInProgress))
                {
                    playerUnsafe = true;
                    break;
                }
            }

            var holdContext = new AEDv2BoundaryHoldContext
            {
                StalkerUnsafeState = stalkerUnsafe,
                PlayerDownedOrReviving = playerUnsafe,
                ExpectedPhaseName = completedPhase
            };

            Debug.LogWarning(
                $"[AED_V2][BOUNDARY_DIAG] " +
                $"safe={safe} " +
                $"stalkerState={stalkerDiag?.ReplicatedState} " +
                $"special={stalkerDiag?.ReplicatedSpecialPhaseValue} " +
                $"playerUnsafe={playerUnsafe} " +
                $"complete={evidence?.TelemetryCompleteness} " +
                $"fingerprintValid={evidence?.HasValidFingerprint()} " +
                $"matchOk={evidence?.MatchId == matchId} " +
                $"rosterOk={evidence?.RosterIdentity == runtime.AEDv2RosterIdentity} " +
                $"ordinal={evidence?.PhaseOrdinal}/{nextOrdinal} " +
                $"elapsed={evidence?.ElapsedSeconds:F1} " +
                $"alive={evidence?.AlivePlayers} " +
                $"noise={evidence?.AcceptedNoiseCount} " +
                $"downs={evidence?.DownCount} " +
                $"eliminated={evidence?.EliminatedCount} " +
                $"objectives={evidence?.ObjectiveProgress} " +
                $"bounded={previous.IsBounded()} " +
                $"reasons={string.Join(",", evidence?.ReasonCodes ?? Array.Empty<string>())}"
            );
            var proposed = AEDv2BoundaryPolicy.TryPropose(previous, evidence,
                matchId, runtime.AEDv2RosterIdentity, nextOrdinal, safe, point,
                out var nextPlan, out var key, out var reason, rosterSafety,
                holdContext);
            if (!proposed || BackendAdaptiveInputSnapshotProvider.Current == null)
            {
                _aedv2Boundary.Hold(proposed ? "AED_V2_SNAPSHOT_UNAVAILABLE" : reason);
                ScenarioConfigAuthorityRuntime.Instance?.AuditV2(matchId, Guid.Empty,
                    point, "HOLD", proposed ? "AED_V2_SNAPSHOT_UNAVAILABLE" : reason,
                    proposed ? key : (AEDv2Key?)null,
                    proposed ? previous.Get(key) : (double?)null,
                    proposed ? nextPlan.Get(key) : (double?)null,
                    previous.Fingerprint(), evidence?.EvidenceFingerprint);
                CompletePhaseTransition(expected, next, runtime, afterTransition);
                return true;
            }

            LogAEDv2PolicyMetrics(evidence, key, previous, nextPlan);

            var sourceReason = "SOURCE_SNAPSHOT_UNAVAILABLE";
            if (!runtime.TryGetAEDPhase8SourceReferences(evidence.PhaseOrdinal, out var sourceReferences) ||
                !runtime.TryGetAEDPhase8SourceSnapshot(evidence.PhaseOrdinal, out var sourceSnapshot) ||
                !AEDPhase8SourceUploadBuilderV1.TryBuild(matchId, evidence.PhaseOrdinal,
                    evidence.EvidenceFingerprint, runtime.AEDv2RosterIdentity,
                    sourceReferences, sourceSnapshot, out var sourceUpload, out sourceReason))
            {
                _aedv2Boundary.Hold(sourceReason);
                Debug.LogWarning($"[AED_P8][GAMEPLAY_HOLD] reason={sourceReason}");
                CompletePhaseTransition(expected, next, runtime, afterTransition);
                return true;
            }

            var decisionId = ScenarioConfigAuthorityRuntime.CreateDecisionId(matchId,
                point, PhaseName(next), nextOrdinal);
            var values = new double[AEDv2Catalog.All.Count];
            foreach (var spec in AEDv2Catalog.All)
                values[(int)spec.Key] = nextPlan.Get(spec.Key);
            var request = new AEDPlanV2Request
            {
                decisionId = decisionId.ToString("D"),
                phaseOrdinal = (int)nextOrdinal,
                decisionPoint = point == ScenarioDecisionPoint.FinalHuntSetup
                    ? "FINAL_HUNT_SETUP" : "ALLOWED_PHASE_BOUNDARY",
                policyVersion = "AED_V2_POLICY_V2",
                baselineVersion = "AED_DIFFICULTY_V2|NORMAL",
                previousPlanFingerprint = previous.Fingerprint(),
                resultingPlanFingerprint = nextPlan.Fingerprint(),
                changedKey = key.ToString(),
                previousValue = previous.Get(key),
                appliedValue = nextPlan.Get(key),
                adaptationIntent = nextPlan.Get(key) == AEDv2Catalog.Find(key).Relief
                    ? "RELIEVE" : "INCREASE_PRESSURE",
                decisionReason = "CURRENT_MATCH_EVIDENCE",
                snapshotId = BackendAdaptiveInputSnapshotProvider.Current.SnapshotId.ToString("D"),
                snapshotFingerprint = BackendAdaptiveInputSnapshotProvider.Current.SnapshotFingerprint,
                evidenceFingerprint = evidence.EvidenceFingerprint,
                rosterIdentity = runtime.AEDv2RosterIdentity,
                commitStatus = "COMMITTED",
                planValues = values
            };
            var transaction = new AEDv2BoundaryTransaction(matchId, decisionId,
                expected.ToString(), next.ToString(), nextOrdinal,
                runtime.AEDv2RosterIdentity, evidence.EvidenceFingerprint,
                previous.Fingerprint(), nextPlan, key, request);
            AEDv2E2ELog.State("PROPOSAL", decisionId: decisionId);
            var api = new AEDSnapshotApiService();
            return _aedv2Boundary.TryBegin(transaction,
                async token => await UploadPhase8SourcesAsync(matchId, sourceUpload, token)
                    ? await api.SubmitPlanAsync(matchId, request, token) : null,
                approval => RevalidateAEDv2Boundary(transaction, approval),
                approval => CommitAEDv2Boundary(transaction, approval),
                () => CompletePhaseTransition(expected, next,
                    MatchAuthorityRuntime.Instance, afterTransition),
                token => api.ConfirmPlanAppliedAsync(matchId, decisionId,
                    nextPlan.Fingerprint(), token),
                () => api.LastPlanSubmitRetryable,
                () => CompletePhaseTransition(expected, next,
                    MatchAuthorityRuntime.Instance, afterTransition),
                token => api.AbortPlanAsync(matchId, decisionId, token));
        }

        private void RecordCompletedPhase(MatchAuthorityRuntime runtime,
            string completedPhase, NetworkMatchPhase previousPhase)
        {
            if (completedPhase.StartsWith("DEBUG_SKIP_", StringComparison.Ordinal))
                runtime?.MarkAEDv2EvidenceIncomplete();
            runtime?.RecordPhaseCompleted(
                BuildKey("phase-completed-" + completedPhase.ToLowerInvariant()),
                PhaseName(previousPhase),
                "OBJECTIVE_COMPLETED");
        }

        private void CompletePhaseTransition(NetworkMatchPhase previousPhase,
            NetworkMatchPhase next, MatchAuthorityRuntime runtime,
            Action afterTransition)
        {
            if (!Object.HasStateAuthority || Status != NetworkMatchStatus.Running
                || CurrentPhase != previousPhase) return;
            CurrentPhase = next;
            AdvancePhaseOrdinal();
            if (IsZoneBoundary(previousPhase, next))
            {
                ResetPlayerReviveBudgetsAuthoritative();
                AEDv2E2ELog.State("REVIVE_RESET");

                // Normal zone progression opens the route; players keep their position.
                // Debug skips explicitly teleport through their own entry points.
            }
            afterTransition?.Invoke();

            if (next != NetworkMatchPhase.Escape
                && next != NetworkMatchPhase.MatchEnded)
            {
                var decisionPoint =
                    next == NetworkMatchPhase.FinalHunt
                        ? ScenarioDecisionPoint.FinalHuntSetup
                        : ScenarioDecisionPoint.AllowedPhaseBoundary;

                var phaseContext =
                    PhaseName(next);

                OpenScenarioDecisionWindow(
                    decisionPoint,
                    phaseContext);

                try
                {
                    ResolveScenarioConfigAuthoritative(
                        decisionPoint,
                        phaseContext);
                }
                finally
                {
                    CloseScenarioDecisionWindow();
                }
            }
            runtime?.RecordPhaseStarted(
                BuildKey("phase-started-" + next.ToString().ToLowerInvariant()),
                PhaseName(next),
                "PREVIOUS_PHASE_COMPLETED");
            HandleReplicatedStateChanged();
            RuntimeLog.Log(
                RuntimeLogCategory.MatchState,
                $"[MatchState] Phase {previousPhase} -> {next}.");
            AEDv2E2ELog.State("PHASE_ADVANCED");
        }

        private bool RevalidateAEDv2Boundary(AEDv2BoundaryTransaction transaction,
            AEDPlanV2Data approval)
        {
            var runtime = MatchAuthorityRuntime.Instance;
            var enabled = ScenarioConfigAuthorityRuntime.Instance?
                .RuntimeSettings?.ExtendedPolicyGameplayEnabled == true;

            return NetworkMatchStateRules.CanApplyAEDv2Gameplay(
                    enabled,
                    runtime?.RequestedScenarioResolutionMode ?? ScenarioResolutionMode.Fixed,
                    runtime?.Difficulty ?? MatchDifficulty.Normal)
                && Object.HasStateAuthority
                && Status == NetworkMatchStatus.Running
                && CurrentPhase.ToString() == transaction.ExpectedPhase
                && PhaseOrdinal + 1 == transaction.PhaseOrdinal
                && runtime != null && runtime.MatchId == transaction.MatchId
                && runtime.AEDv2RosterIdentity == transaction.RosterIdentity
                && runtime.LastFrozenAEDv2Evidence?.EvidenceFingerprint
                    == transaction.EvidenceFingerprint
                && approval != null
                && approval.resultingPlanFingerprint == transaction.Plan.Fingerprint()
                && IsAEDv2BoundarySafe();
        }

        private bool CommitAEDv2Boundary(AEDv2BoundaryTransaction transaction,
            AEDPlanV2Data approval)
        {
            var runtime = MatchAuthorityRuntime.Instance;
            var enabled = ScenarioConfigAuthorityRuntime.Instance?
                .RuntimeSettings?.ExtendedPolicyGameplayEnabled == true;

            if (!NetworkMatchStateRules.CanApplyAEDv2Gameplay(
                    enabled,
                    runtime?.RequestedScenarioResolutionMode ?? ScenarioResolutionMode.Fixed,
                    runtime?.Difficulty ?? MatchDifficulty.Normal))
                return false;

            if (!AEDv2Authority.CommitBoundary(transaction.MatchId,
                    transaction.DecisionId, transaction.PhaseOrdinal,
                    transaction.RosterIdentity, transaction.EvidenceFingerprint,
                    transaction.Plan, transaction.ChangedKey, approval,
                    Object.HasStateAuthority, Status == NetworkMatchStatus.Running,
                    IsAEDv2BoundarySafe(), out var reason))
            {
                ScenarioConfigAuthorityRuntime.Instance?.AuditV2(transaction.MatchId,
                    transaction.DecisionId, ScenarioDecisionPoint.AllowedPhaseBoundary,
                    "Reject", reason, transaction.ChangedKey,
                    null, null, transaction.PreviousPlanFingerprint,
                    transaction.EvidenceFingerprint);
                return false;
            }
            if (!AEDv2Authority.TryGetApplied(transaction.MatchId,
                    out var plan, out var revision)) return false;
            AEDv2PlanRevision = revision;
            AEDv2PlanFingerprint = plan.Fingerprint();
            AEDv2E2ELog.State("LOCAL_COMMIT", decisionId: transaction.DecisionId);
            ScenarioConfigAuthorityRuntime.Instance?.AuditV2(transaction.MatchId,
                transaction.DecisionId, approval.decisionPoint == "FINAL_HUNT_SETUP"
                    ? ScenarioDecisionPoint.FinalHuntSetup
                    : ScenarioDecisionPoint.AllowedPhaseBoundary,
                "Applied", "AED_V2_BOUNDARY_APPLIED", transaction.ChangedKey,
                transaction.Request.previousValue, transaction.Request.appliedValue,
                plan.Fingerprint(), transaction.EvidenceFingerprint);
            return true;
        }

        private static bool HasUnsafeAEDMinion()
        {
            return FindObjectsByType<
                    EchoProtocol.AI.Minions.CreepMinionRuntime>()
                .Any(minion =>
                    minion != null &&
                    minion.State is
                        EchoProtocol.AI.Minions.CreepMinionState.Track or
                        EchoProtocol.AI.Minions.CreepMinionState.Harass);
        }

        private bool IsAEDv2BoundarySafe()
        {
            var stalker = FindAnyObjectByType<EchoProtocol.AI.Stalker.Networking.StalkerFusionRuntime>();
            if (stalker == null || stalker.ReplicatedSpecialPhaseValue != 0
                || stalker.ReplicatedState == EchoProtocol.AI.Stalker.StalkerState.CHASE
                || stalker.ReplicatedState == EchoProtocol.AI.Stalker.StalkerState.ATTACK
                || stalker.ReplicatedState == EchoProtocol.AI.Stalker.StalkerState.RECOVER)
                return false;
            if (HasUnsafeAEDMinion())
                return false;
            foreach (var player in Runner.ActivePlayers)
                if (Runner.TryGetPlayerObject(player, out var playerObject)
                    && playerObject.TryGetComponent<NetworkPlayerLifeState>(out var life)
                    && (life.IsDowned || life.IsReviveInProgress)) return false;
            return true;
        }

        private void EvaluateAEDv2BoundaryShadow(MatchAuthorityRuntime authority,
            NetworkMatchPhase next)
        {
            var settings = ScenarioConfigAuthorityRuntime.Instance?.RuntimeSettings;
            if (authority == null || settings == null
                || authority.RequestedScenarioResolutionMode
                    != ScenarioResolutionMode.Adaptive
                || authority.Difficulty != MatchDifficulty.Normal
                || (!settings.ExtendedPolicyShadowEnabled
                    && !settings.ExtendedPolicyGameplayEnabled)) return;

            var safe = true;
            var stalkerUnsafe = false;
            var minionUnsafe = HasUnsafeAEDMinion();
            if (minionUnsafe)
                safe = false;
            var playerUnsafe = false;
            var stalker = FindAnyObjectByType<EchoProtocol.AI.Stalker.Networking.StalkerFusionRuntime>();
            if (stalker == null || stalker.ReplicatedSpecialPhaseValue != 0
                || stalker.ReplicatedState == EchoProtocol.AI.Stalker.StalkerState.CHASE
                || stalker.ReplicatedState == EchoProtocol.AI.Stalker.StalkerState.ATTACK
                || stalker.ReplicatedState == EchoProtocol.AI.Stalker.StalkerState.RECOVER)
            {
                safe = false;
                stalkerUnsafe = true;
            }
            foreach (var player in Runner.ActivePlayers)
                if (Runner.TryGetPlayerObject(player, out var playerObject)
                    && playerObject.TryGetComponent<NetworkPlayerLifeState>(out var life)
                    && (life.IsDowned || life.IsReviveInProgress))
                {
                    safe = false;
                    playerUnsafe = true;
                }

            var previous = AEDv2Authority.TryGetApplied(authority.MatchId,
                out var applied, out _) ? applied : AEDv2Plan.Normal();
            var point = next == NetworkMatchPhase.FinalHunt
                ? ScenarioDecisionPoint.FinalHuntSetup
                : ScenarioDecisionPoint.AllowedPhaseBoundary;
            var rosterSafety = AEDv2RosterSafety.FromEvidence(
                authority.AEDv2BoundUserIds,
                authority.LastFrozenAEDv2PlayerEvidence);
            uint ordinalBeforeTransition = PhaseOrdinal == 0 ? uint.MaxValue : PhaseOrdinal - 1u;
            var phase8Gate = AEDPhase8IntegrationGateV1.Evaluate(
                authority.MatchId, authority.AEDv2RosterIdentity,
                ordinalBeforeTransition, authority.LastFrozenAEDv2Evidence,
                authority.LastFrozenAEDCurrentPressure, rosterSafety,
                Object.HasStateAuthority,
                authority.RequestedScenarioResolutionMode == ScenarioResolutionMode.Adaptive && authority.Difficulty == MatchDifficulty.Normal,
                safe, stalkerUnsafe, playerUnsafe);
            RuntimeLog.Log(RuntimeLogCategory.Aed,
                $"[AED_P8][LOCAL_GATE] " +
                $"eligible={phase8Gate.LocallyEligible} " +
                $"reason={phase8Gate.ReasonCode} " +
                $"canApply={phase8Gate.CanApplyGameplay} " +
                $"minionUnsafe={minionUnsafe}");
            if (settings.ExtendedPolicyShadowEnabled &&
                authority.LastFrozenAEDv2Evidence != null)
            {
                var frozen = authority.LastFrozenAEDv2Evidence;
                if (!authority.TryGetAEDPhase8SourceReferences(frozen.PhaseOrdinal, out var sourceReferences) ||
                    !authority.TryGetAEDPhase8SourceSnapshot(frozen.PhaseOrdinal, out var sourceSnapshot))
                    Debug.LogWarning("[AED_P8][SOURCE_UPLOAD_HOLD] reason=SOURCE_SNAPSHOT_UNAVAILABLE");
                else if (!AEDPhase8SourceUploadBuilderV1.TryBuild(authority.MatchId, frozen.PhaseOrdinal, frozen.EvidenceFingerprint,
                             authority.AEDv2RosterIdentity, sourceReferences, sourceSnapshot, out var sourceUpload, out var buildReason))
                    Debug.LogWarning($"[AED_P8][SOURCE_UPLOAD_HOLD] reason={buildReason}");
                else
                    _ = UploadPhase8SourcesAsync(authority.MatchId, sourceUpload);
            }
            if (settings.ExtendedPolicyShadowEnabled && phase8Gate.LocallyEligible)
            {
                var frozenEvidence = authority.LastFrozenAEDv2Evidence;
                _ = ProbePhase8CanonicalEvidenceAsync(authority.MatchId, frozenEvidence.PhaseOrdinal, frozenEvidence.EvidenceFingerprint);
            }
            var holdContext = new AEDv2BoundaryHoldContext
            {
                StalkerUnsafeState = stalkerUnsafe,
                PlayerDownedOrReviving = playerUnsafe,
                ExpectedPhaseName = authority.LastFrozenAEDv2Evidence?.CompletedPhase
            };
            var proposed = AEDv2BoundaryPolicy.TryPropose(previous,
                authority.LastFrozenAEDv2Evidence, authority.MatchId,
                authority.AEDv2RosterIdentity, PhaseOrdinal, safe,
                point,
                out var nextPlan, out var key, out var reason,
                rosterSafety, holdContext);
            if (proposed)
                LogAEDv2PolicyMetrics(authority.LastFrozenAEDv2Evidence, key, previous, nextPlan);
            RuntimeLog.Log(RuntimeLogCategory.Aed,
                proposed
                    ? $"[AED_V2][BOUNDARY_SHADOW] phase={next} key={key} plan={nextPlan.Fingerprint()} evidence={authority.LastFrozenAEDv2Evidence.EvidenceFingerprint}"
                    : $"[AED_V2][BOUNDARY_HOLD] phase={next} reason={reason}");
            ScenarioConfigAuthorityRuntime.Instance?.AuditV2(authority.MatchId,
                ScenarioConfigAuthorityRuntime.CreateDecisionId(authority.MatchId,
                    point, PhaseName(next), PhaseOrdinal),
                point,
                proposed ? "ShadowOnly" : "HOLD",
                proposed ? settings.ExtendedPolicyGameplayEnabled
                    ? "AED_V2_BOUNDARY_GAMEPLAY_NOT_APPROVED"
                    : "AED_V2_BOUNDARY_SHADOW_ONLY" : reason,
                proposed ? key : (AEDv2Key?)null,
                proposed ? previous.Get(key) : (double?)null,
                proposed ? nextPlan.Get(key) : (double?)null,
                proposed ? nextPlan.Fingerprint() : previous.Fingerprint(),
                authority.LastFrozenAEDv2Evidence?.EvidenceFingerprint);
            if (proposed && BackendAdaptiveInputSnapshotProvider.Current != null)
            {
                var values = new double[AEDv2Catalog.All.Count];
                foreach (var spec in AEDv2Catalog.All)
                    values[(int)spec.Key] = nextPlan.Get(spec.Key);
                var request = new AEDPlanV2Request
                {
                    decisionId = ScenarioConfigAuthorityRuntime.CreateDecisionId(
                        authority.MatchId, point, PhaseName(next), PhaseOrdinal).ToString("D"),
                    phaseOrdinal = (int)PhaseOrdinal,
                    decisionPoint = point == ScenarioDecisionPoint.FinalHuntSetup
                        ? "FINAL_HUNT_SETUP" : "ALLOWED_PHASE_BOUNDARY",
                    policyVersion = "AED_V2_POLICY_V2",
                    baselineVersion = "AED_DIFFICULTY_V2|NORMAL",
                    previousPlanFingerprint = previous.Fingerprint(),
                    resultingPlanFingerprint = nextPlan.Fingerprint(),
                    changedKey = key.ToString(),
                    previousValue = previous.Get(key),
                    appliedValue = nextPlan.Get(key),
                    adaptationIntent = nextPlan.Get(key) == AEDv2Catalog.Find(key).Relief
                        ? "RELIEVE" : "INCREASE_PRESSURE",
                    decisionReason = "CURRENT_MATCH_EVIDENCE",
                    snapshotId = BackendAdaptiveInputSnapshotProvider.Current.SnapshotId.ToString("D"),
                    snapshotFingerprint = BackendAdaptiveInputSnapshotProvider.Current.SnapshotFingerprint,
                    evidenceFingerprint = authority.LastFrozenAEDv2Evidence.EvidenceFingerprint,
                    rosterIdentity = authority.AEDv2RosterIdentity,
                    commitStatus = "SHADOW_ONLY",
                    planValues = values
                };
                _ = SubmitAEDv2BoundaryShadowAsync(authority.MatchId, request);
            }
        }

        private static async Task ProbePhase8CanonicalEvidenceAsync(Guid matchId, uint completedOrdinal, string fingerprint)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var receipt = await new AEDSnapshotApiService().ProbeDirectorEvidenceAsync(matchId, completedOrdinal, fingerprint, timeout.Token);
                RuntimeLog.Log(RuntimeLogCategory.Aed, $"[AED_P8][BACKEND_EVIDENCE] match={matchId:D} phase={completedOrdinal} canonicalVerified={receipt?.canonicalEvidenceVerified == true} extendedVerified={receipt?.extendedMetricsVerified == true} ledgerVerified={receipt?.resourceLedgerVerified == true} gameplayApproved={receipt?.gameplayApproved == true} reason={receipt?.reasonCode ?? "UNVERIFIED"}");
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[AED_P8][BACKEND_EVIDENCE] match={matchId:D} phase={completedOrdinal} failure={exception.GetType().Name}");
            }
        }

        private static async Task<bool> UploadPhase8SourcesAsync(Guid matchId, AEDPhase8SourceUploadDtoV1 request,
            CancellationToken cancellationToken = default)
        {
            if (matchId == Guid.Empty || request == null) return false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(25));
                var api = new AEDSnapshotApiService();
                var probe = await api.ProbeDirectorEvidenceAsync(matchId, (uint)request.completedPhaseOrdinal, request.evidenceFingerprint, timeout.Token);
                if (probe?.canonicalEvidenceVerified != true)
                {
                    Debug.LogWarning("[AED_P8][SOURCE_UPLOAD_HOLD] reason=CANONICAL_EVIDENCE_UNAVAILABLE");
                    return false;
                }
                var result = await api.VerifyDirectorSourcesAsync(matchId, request, timeout.Token);
                Debug.Log($"[AED_P8][SOURCE_UPLOAD] version={request.sourceVersion} phase={request.completedPhaseOrdinal} references={request.sourceEvents.Length} supply={request.supply.Length} minions={request.minions.Length} canonical={result?.canonicalVerified == true} supplyVerified={result?.supplyLedgerVerified == true} minionVerified={result?.minionPopulationVerified == true} reason={result?.reasonCode ?? "UNVERIFIED"}");
                return result?.CompleteForGameplay == true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[AED_P8][SOURCE_UPLOAD] {exception.GetType().Name}");
                return false;
            }
        }

        private static void LogAEDv2PolicyMetrics(
            AEDv2CurrentMatchEvidence evidence,
            AEDv2Key key,
            AEDv2Plan previous,
            AEDv2Plan nextPlan)
        {
            if (evidence == null || evidence.ElapsedSeconds < 30) return;
            var minutes = evidence.ElapsedSeconds / 60.0;
            AEDv2E2ELog.State(
                "POLICY_METRICS",
                fields:
                    $"downs={evidence.DownCount} " +
                    $"revives={evidence.ReviveCount} " +
                    $"eliminated={evidence.EliminatedCount} " +
                    $"noise={evidence.AcceptedNoiseCount} " +
                    $"tools={evidence.TeamToolUseCount} " +
                    $"objectives={evidence.ObjectiveProgress} " +
                    $"downsPerMin={evidence.DownCount / minutes:F3} " +
                    $"noisePerMin={evidence.AcceptedNoiseCount / minutes:F3} " +
                    $"objectivesPerMin={evidence.ObjectiveProgress / minutes:F3} " +
                    $"changedKey={key} " +
                    $"previous={previous.Get(key):F3} " +
                    $"proposed={nextPlan.Get(key):F3}");
        }

        private static async Task SubmitAEDv2BoundaryShadowAsync(Guid matchId,
            AEDPlanV2Request request)
        {
            try
            {
                if (await new AEDSnapshotApiService().SubmitPlanAsync(matchId, request,
                        CancellationToken.None) == null)
                    Debug.LogWarning("[AED_V2] boundary shadow audit was not confirmed by backend.");
            }
            catch (Exception exception)
            {
                Debug.LogWarning("[AED_V2] boundary shadow audit failed: " + exception.GetType().Name);
            }
        }

        private bool TryEndMatch(
            NetworkMatchResult result,
            NetworkMatchEndReason reason,
            PlayerRef actor)
        {
            if (!IsGameplayReleased) return false;
            if (!Object.HasStateAuthority || !NetworkMatchStateRules.CanEnd(Status, result))
            {
                return false;
            }

            RefreshResultRosterAuthoritative();
            bool isPurge = AlienHuntMission.Instance != null;
            int survivorCount = 0;
            for (int i = 0; i < 4; i++)
            {
                var entry = GetResultRosterEntry(i);
                if (entry.Present && entry.HasLifeState
                    && NetworkPlayerLifeStateRules.SurvivedMatch(entry.LifeStatus, isPurge,
                        result == NetworkMatchResult.Win, entry.Disconnected))
                    survivorCount++;
            }
            var objectiveCompletion = CalculateObjectiveCompletion(CurrentPhase, result);
            if (isPurge)
                objectiveCompletion = AlienHuntMission.Instance.Burned / 9f;
            FinalDurationSeconds = Mathf.Clamp(
                EffectiveMatchDurationSeconds - Remaining(MatchTimer), 0f, EffectiveMatchDurationSeconds);
            FinalObjectiveCompletion = objectiveCompletion;
            if (result == NetworkMatchResult.Win
                && CurrentPhase == NetworkMatchPhase.FinalHunt
                && Zone3MissionDirector.IsSciFiSceneLoaded)
            {
                MatchAuthorityRuntime.Instance?.RecordPhaseCompleted(
                    BuildKey("phase-completed-final_hunt"),
                    "FINAL_HUNT",
                    "OBJECTIVE_COMPLETED");
            }
            Status = NetworkMatchStatus.Ended;
            CurrentPhase = NetworkMatchPhase.MatchEnded;
            Result = result;
            EndReason = reason;
            LastActor = actor;
            FinalSurvivorCount = survivorCount;
            EscapeTimer = TickTimer.None;
            EscapeDurationSeconds = 0f;
            MatchTimer = TickTimer.None;
            ReturnToResultTimer = TickTimer.CreateFromSeconds(
                Runner,
                Mathf.Max(0.1f, _resultTransitionDelaySeconds));
            ReturnToResultRequested = false;
            EndOrdinal++;
            if (EndOrdinal == 0) EndOrdinal = 1;
            AdvancePhaseOrdinal();

            var authorityRuntime = MatchAuthorityRuntime.Instance;
            authorityRuntime?.QueueMatchResult(
                result == NetworkMatchResult.Win ? "WIN" : "LOSE",
                objectiveCompletion);
            authorityRuntime?.RecordMatchEnded(
                BuildKey("match-ended"),
                result == NetworkMatchResult.Win ? "SUCCESS" : "FAILURE",
                survivorCount,
                ReasonCode(reason));
            HandleReplicatedStateChanged();
            RuntimeLog.Log(
                RuntimeLogCategory.MatchState,

                $"[MatchState] Match ended result={result}, reason={reason}, survivors={survivorCount}.");
            return true;
        }

        public ResultRosterEntry GetResultRosterEntry(int index)
        {
            return index switch
            {
                0 => ResultRoster0,
                1 => ResultRoster1,
                2 => ResultRoster2,
                3 => ResultRoster3,
                _ => default
            };
        }

        /// <summary>Called before the lifecycle removes a disconnected player's network object.</summary>
        public void RecordResultRosterPlayerAuthoritative(LobbyPlayerState player)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority
                || IsEnded || player == null || player.Object == null
                || !player.Object.IsValid || !player.IsGameplayPlayer)
                return;

            var playerObjectId = player.Object.Id;
            if (!playerObjectId.IsValid) return;
            var backendUserId = player.BackendUserId;

            int slot = -1;
            int firstEmpty = -1;
            for (int i = 0; i < 4; i++)
            {
                var existing = GetResultRosterEntry(i);
                if (existing.Present
                    && (existing.PlayerObjectId == playerObjectId
                        || (backendUserId.Length > 0
                            && existing.BackendUserId == backendUserId)))
                {
                    slot = i;
                    break;
                }
                if (!existing.Present && firstEmpty < 0) firstEmpty = i;
            }

            if (slot < 0) slot = firstEmpty;
            if (slot < 0)
            {
                Debug.LogWarning("[MatchState] Result roster is full; extra gameplay player was not recorded.");
                return;
            }

            var life = player.GetComponent<NetworkPlayerLifeState>();
            var entry = new ResultRosterEntry
            {
                Present = true,
                PlayerObjectId = playerObjectId,
                BackendUserId = player.BackendUserId,
                Name = player.OperatorName,
                Disconnected = player.Disconnected,
                HasLifeState = life != null,
                LifeStatus = life != null ? life.Status : NetworkPlayerLifeStatus.Alive,
                DownCount = life != null ? Mathf.Max(0, life.MatchDownCount) : -1,
                ReviveCount = life != null ? Mathf.Max(0, life.MatchReviveCount) : -1,
                RescuesPerformed = player.TryGetComponent<NetworkPlayerInteractor>(out var interactor)
                    ? Mathf.Max(0, interactor.FirstAidRevivesUsedThisMatch) : -1,
                HasObjectiveContribution = player.HasObjectiveContribution,
                ObjectiveActions = Mathf.Max(0, player.ObjectiveActions)
            };

            var previous = GetResultRosterEntry(slot);
            if (previous.Present && previous.PlayerObjectId == entry.PlayerObjectId
                && previous.BackendUserId == entry.BackendUserId
                && previous.Name == entry.Name
                && (bool)previous.Disconnected == (bool)entry.Disconnected
                && (bool)previous.HasLifeState == (bool)entry.HasLifeState
                && previous.LifeStatus == entry.LifeStatus
                && previous.DownCount == entry.DownCount
                && previous.ReviveCount == entry.ReviveCount
                && previous.RescuesPerformed == entry.RescuesPerformed
                && (bool)previous.HasObjectiveContribution == (bool)entry.HasObjectiveContribution
                && previous.ObjectiveActions == entry.ObjectiveActions)
                return;

            switch (slot)
            {
                case 0: ResultRoster0 = entry; break;
                case 1: ResultRoster1 = entry; break;
                case 2: ResultRoster2 = entry; break;
                case 3: ResultRoster3 = entry; break;
            }
        }

        private void RefreshResultRosterAuthoritative()
        {
            if (Runner == null) return;
            foreach (var player in Runner.ActivePlayers)
            {
                if (Runner.TryGetPlayerObject(player, out var playerObject)
                    && playerObject != null
                    && playerObject.TryGetComponent<LobbyPlayerState>(out var lobbyState))
                    RecordResultRosterPlayerAuthoritative(lobbyState);
            }
        }

        private void HandlePlayerLifeStateChanged(NetworkPlayerLifeState _)
        {
            if (Object == null || !Object.HasStateAuthority || IsEnded || _endingForTeamDowned) return;

            CountFinalPlayers(
                out var survivorCount,
                out var activeCount,
                out var trackedCount,
                out var downedCount,
                out var nonDownedMatchActiveCount);

            if (_.Status != NetworkPlayerLifeStatus.Escaped
                && (CurrentPhase == NetworkMatchPhase.Escape
                    || (Zone3MissionDirector.IsSciFiSceneLoaded
                        && CurrentPhase == NetworkMatchPhase.FinalHunt))
                && survivorCount > 0 && nonDownedMatchActiveCount == 0)
            {
                TryEndMatch(NetworkMatchResult.Win, NetworkMatchEndReason.PlayerEscaped, LastActor);
                return;
            }

            if (trackedCount > 0
                && survivorCount == 0
                && downedCount > 0
                && nonDownedMatchActiveCount == 0)
            {
                _endingForTeamDowned = true;
                try
                {
                    EliminateDownedPlayersAuthoritative();
                    TryEndMatch(
                        NetworkMatchResult.Lose,
                        NetworkMatchEndReason.AllPlayersEliminated,
                        PlayerRef.None);
                }
                finally
                {
                    _endingForTeamDowned = false;
                }
                return;
            }

            if (trackedCount > 0 && activeCount == 0 && survivorCount == 0)
            {
                TryEndMatch(
                    NetworkMatchResult.Lose,
                    NetworkMatchEndReason.AllPlayersEliminated,
                    PlayerRef.None);
            }
        }

        private void CountFinalPlayers(
            out int survivorCount,
            out int activeCount,
            out int trackedCount)
        {
            CountFinalPlayers(
                out survivorCount,
                out activeCount,
                out trackedCount,
                out _,
                out _);
        }

        private void CountFinalPlayers(
            out int survivorCount,
            out int activeCount,
            out int trackedCount,
            out int downedCount,
            out int nonDownedMatchActiveCount)
        {
            survivorCount = 0;
            activeCount = 0;
            trackedCount = 0;
            downedCount = 0;
            nonDownedMatchActiveCount = 0;
            var counted = new System.Collections.Generic.HashSet<NetworkId>();
            foreach (var player in Runner.ActivePlayers)
            {
                if (!Runner.TryGetPlayerObject(player, out var playerObject)
                    || playerObject == null
                    || !playerObject.TryGetComponent<LobbyPlayerState>(out var lobbyState)
                    || !lobbyState.IsGameplayPlayer
                    || !playerObject.TryGetComponent<NetworkPlayerLifeState>(out var lifeState))
                {
                    continue;
                }

                trackedCount++;
                counted.Add(playerObject.Id);
                if (lifeState.Status == NetworkPlayerLifeStatus.Escaped) survivorCount++;
                else if (lifeState.IsMatchActive)
                {
                    activeCount++;
                    if (lifeState.IsDowned)
                    {
                        downedCount++;
                    }
                    else
                    {
                        nonDownedMatchActiveCount++;
                    }
                }
            }
            // A living teammate with a retained reconnect reservation can still
            // return and rescue the team. Do not declare a wipe before its deadline.
            foreach (var state in FindObjectsByType<LobbyPlayerState>(FindObjectsSortMode.None))
            {
                if (state.Object == null || !state.Object.IsValid || counted.Contains(state.Object.Id)
                    || !state.IsGameplayPlayer || !state.Disconnected
                    || state.DisconnectExpiresAtUtc <= DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                    || !state.TryGetComponent<NetworkPlayerLifeState>(out var life) || !life.IsMatchActive) continue;
                trackedCount++;
                activeCount++;
                if (life.IsDowned) downedCount++; else nonDownedMatchActiveCount++;
            }
        }

        private void EliminateDownedPlayersAuthoritative()
        {
            foreach (var player in Runner.ActivePlayers)
            {
                if (!Runner.TryGetPlayerObject(player, out var playerObject)
                    || playerObject == null
                    || !playerObject.TryGetComponent<LobbyPlayerState>(out var lobbyState)
                    || !lobbyState.IsGameplayPlayer
                    || !playerObject.TryGetComponent<NetworkPlayerLifeState>(out var lifeState)
                    || !lifeState.IsDowned)
                {
                    continue;
                }

                lifeState.ForceEliminateAuthoritative(
                    NetworkPlayerLifeTransitionCause.Bleedout,
                    "TEAM_DOWNED");
            }
        }

        private void ResetZone2AuthoritativeState()
        {
            RelayCompletionMask = 0;
            SecurityTerminalDiscovered = false;
            SecurityHoldCompleted = false;
            PowerAuthorizationAvailable = false;
            PowerAuthorizationCode = string.Empty;
            ZoneDoorsUnlocked = false;
            PowerPuzzleCompleted = false;
            RestoreMainPowerCompleted = false;
            ClearSecurityHoldParticipants();
            SecurityHoldDurationSeconds = 0f;
            SecurityHoldAccumulatedSeconds = 0f;
            RelayRepairWindowTimer = TickTimer.None;
            RelayRepairResetNoticeTimer = TickTimer.None;
            RelayA1Operator = PlayerRef.None;
            RelayA2Operator = PlayerRef.None;
            RelayB1Operator = PlayerRef.None;
            RelayB2Operator = PlayerRef.None;
            _relayA1NoiseTimer = TickTimer.None;
            _relayA2NoiseTimer = TickTimer.None;
            _relayB1NoiseTimer = TickTimer.None;
            _relayB2NoiseTimer = TickTimer.None;
            for (int index = 0; index < _relayOverloadNoiseTimers.Length; index++)
            {
                _relayOverloadNoiseTimers[index] = TickTimer.None;
                _relayOverloadNoiseSequences[index] = 0;
            }
            _securityHoldNoiseTimer = TickTimer.None;
            _frigateNoiseTimer = TickTimer.None;
            _frigateNoiseSequence = 0;
            _hasFrigateNoisePose = false;
            _lastFrigateNoisePosition = Vector3.zero;
            _lastFrigateNoiseRotation = Quaternion.identity;
            _relayA1NoiseSequence = 0;
            _relayA2NoiseSequence = 0;
            _relayB1NoiseSequence = 0;
            _relayB2NoiseSequence = 0;
            _securityHoldNoiseSequence = 0;
            RelayA1AttemptSeed = 0;
            RelayA2AttemptSeed = 0;
            RelayB1AttemptSeed = 0;
            RelayB2AttemptSeed = 0;
            RelayB1Surge=default;RelayB2Surge=default;
            RelayB1PresetIndex = 0;
            RelayB2PresetIndex = 0;
            RelayB1Channel = -1;
            RelayB2Channel = -1;
            RelayB1Frequency = 0f;
            RelayB2Frequency = 0f;
            RelayB1Phase = 0f;
            RelayB2Phase = 0f;
            RelayB1Synchronizing = false;
            RelayB2Synchronizing = false;
            RelayB1Scanned = false;
            RelayB2Scanned = false;
            RelayB1Slot1 = RelayB1Slot2 = RelayB2Slot1 = RelayB2Slot2 = 0;
            RelayB1Tested = false;
            RelayB2Tested = false;
            RelayB1CleanSeed = RelayB2CleanSeed = 0;
            RelayB1SyncProgress = RelayB2SyncProgress = 0f;
            RelayB1DriftActive = RelayB2DriftActive = false;
            RelayB1DriftWarning = RelayB2DriftWarning = false;
            ZoneAccessFailureCount = 0;
            ZoneAccessCooldown = TickTimer.None;
            Zone2RelayRuntimeInitialized = false;
        }

        private bool ShouldResetRelayRepairForSecurityHoldTimeout()
        {
            return Object.HasStateAuthority
                && CurrentPhase == NetworkMatchPhase.Zone2Objective
                && !SecurityHoldCompleted
                && AreAllRelaysOnline
                && RelayRepairWindowTimer.IsRunning
                && RelayRepairWindowTimer.Expired(Runner);
        }

        private void ResetRelayRepairForRetryAuthoritative()
        {
            RelayCompletionMask = 0;
            Zone2Stage = Zone2MissionStage.RepairRelays;
            RelayRepairResetNoticeTimer = TickTimer.CreateFromSeconds(Runner, 6f);
            ClearSecurityHoldParticipants();
            SecurityHoldDurationSeconds = 0f;
            SecurityHoldAccumulatedSeconds = 0f;
            RelayRepairWindowTimer = TickTimer.None;
            RelayA1Operator = PlayerRef.None;
            RelayA2Operator = PlayerRef.None;
            RelayB1Operator = PlayerRef.None;
            RelayB2Operator = PlayerRef.None;
            RelayA1AttemptSeed = 0;
            RelayA2AttemptSeed = 0;
            RelayB1AttemptSeed = 0;
            RelayB2AttemptSeed = 0;
            RelayB1Synchronizing = false;
            RelayB2Synchronizing = false;
            RelayB1Scanned = false;
            RelayB2Scanned = false;
            RelayB1Slot1 = RelayB1Slot2 = RelayB2Slot1 = RelayB2Slot2 = 0;
            RelayB1Tested = false;
            RelayB2Tested = false;
            RelayB1CleanSeed = RelayB2CleanSeed = 0;
            RelayB1SyncProgress = RelayB2SyncProgress = 0f;
            RelayB1DriftActive = RelayB2DriftActive = false;
            RelayB1DriftWarning = RelayB2DriftWarning = false;

            if (TryGetZone2Director(out var director))
            {
                director.SecurityTerminal?.ResetDownload();
                RelayA1AttemptSeed = NewRelayAttemptSeed();
                RelayA2AttemptSeed = NewRelayAttemptSeed();
                RelayB1AttemptSeed = NewRelayAttemptSeed();
                RelayB2AttemptSeed = NewRelayAttemptSeed();

                director.RelayA1?.ResetForRetry(RelayA1AttemptSeed);
                director.RelayA2?.ResetForRetry(RelayA2AttemptSeed);
                if (director.RelayA1 != null)
                {
                    director.RelayA1.ApplyAuthoritativeCircuitScenario(UnityEngine.Random.Range(0, 2), RelayA1AttemptSeed);
                    CaptureRelayACircuitState(RelaySlot.RelayA_1, director.RelayA1);
                }
                if (director.RelayA2 != null)
                {
                    director.RelayA2.ApplyAuthoritativeCircuitScenario(UnityEngine.Random.Range(2, 4), RelayA2AttemptSeed);
                    CaptureRelayACircuitState(RelaySlot.RelayA_2, director.RelayA2);
                }

                RelayB1PresetIndex = ChooseRelayBPreset(director.RelayB1);
                director.RelayB1?.ResetForRetry(RelayB1PresetIndex, RelayB1AttemptSeed);
                RelayB1Channel = director.RelayB1 != null ? director.RelayB1.Snapshot.SelectedChannelIndex : -1;
                RelayB1CleanSeed = 0;
                RelayB1Frequency = director.RelayB1 != null ? director.RelayB1.Snapshot.CurrentFrequency : 0f;
                RelayB1Phase = director.RelayB1 != null ? director.RelayB1.Snapshot.CurrentPhase : 0f;

                RelayB2PresetIndex = ChooseRelayBPreset(director.RelayB2, director.RelayB1, RelayB1PresetIndex, true);
                director.RelayB2?.ResetForRetry(RelayB2PresetIndex, RelayB2AttemptSeed);
                RelayB2Channel = director.RelayB2 != null ? director.RelayB2.Snapshot.SelectedChannelIndex : -1;
                RelayB2CleanSeed = 0;
                RelayB2Frequency = director.RelayB2 != null ? director.RelayB2.Snapshot.CurrentFrequency : 0f;
                RelayB2Phase = director.RelayB2 != null ? director.RelayB2.Snapshot.CurrentPhase : 0f;

            }

            HandleReplicatedStateChanged();
        }

        private bool InitializeZone2RelayRuntimeAuthoritative()
        {
            if (Zone2RelayRuntimeInitialized) return true;
            if (!Object.HasStateAuthority || !TryGetZone2Director(out var director)
                || director.RelayA1 == null || director.RelayA2 == null
                || director.RelayB1 == null || director.RelayB2 == null) return false;

            RelayA1AttemptSeed = NewRelayAttemptSeed();
            director.RelayA1.ApplyAuthoritativeCircuitScenario(UnityEngine.Random.Range(0, 2), RelayA1AttemptSeed);
            CaptureRelayACircuitState(RelaySlot.RelayA_1, director.RelayA1);
            RelayA2AttemptSeed = NewRelayAttemptSeed();
            director.RelayA2.ApplyAuthoritativeCircuitScenario(UnityEngine.Random.Range(2, 4), RelayA2AttemptSeed);
            CaptureRelayACircuitState(RelaySlot.RelayA_2, director.RelayA2);

            RelayB1PresetIndex = ChooseRelayBPreset(director.RelayB1);
            RelayB1AttemptSeed = NewRelayAttemptSeed();
            director.RelayB1.ApplyAuthoritativeAttempt(RelayB1PresetIndex, RelayB1AttemptSeed);
            var b1 = director.RelayB1.Snapshot;
            RelayB1Channel = b1.SelectedChannelIndex;
            RelayB1Frequency = b1.CurrentFrequency;
            RelayB1Phase = b1.CurrentPhase;
            RelayB1Synchronizing = false;
            RelayB1Scanned = false;
            RelayB1Slot1 = RelayB1Slot2 = 0;
            RelayB1Tested = false;
            RelayB1CleanSeed = 0;
            RelayB1SyncProgress = 0f;
            RelayB1DriftActive = false;
            RelayB1DriftWarning = false;

            RelayB2PresetIndex = ChooseRelayBPreset(director.RelayB2, director.RelayB1, RelayB1PresetIndex, true);
            RelayB2AttemptSeed = NewRelayAttemptSeed();
            director.RelayB2.ApplyAuthoritativeAttempt(RelayB2PresetIndex, RelayB2AttemptSeed);
            var b2 = director.RelayB2.Snapshot;
            RelayB2Channel = b2.SelectedChannelIndex;
            RelayB2Frequency = b2.CurrentFrequency;
            RelayB2Phase = b2.CurrentPhase;
            RelayB2Synchronizing = false;
            RelayB2Scanned = false;
            RelayB2Slot1 = RelayB2Slot2 = 0;
            RelayB2Tested = false;
            RelayB2CleanSeed = 0;
            RelayB2SyncProgress = 0f;
            RelayB2DriftActive = false;
            RelayB2DriftWarning = false;
            Zone2RelayRuntimeInitialized = true;
            return true;
        }

        private static int ChooseRelayBPreset(RelayBController controller,
            RelayBController otherController = null, int otherPresetIndex = -1, bool harder = false)
        {
            int count = controller != null && controller.Config != null && controller.Config.Presets != null
                ? controller.Config.Presets.Count
                : 0;
            if (count <= 1) return 0;

            RelayBPreset other = otherController != null && otherController.Config != null && otherPresetIndex >= 0
                ? otherController.Config.GetPreset(otherPresetIndex) : null;
            int selected = -1;
            int candidates = 0;
            for (int index = 0; index < count; index++)
            {
                var preset = controller.Config.GetPreset(index);
                if (preset == null || preset.Candidates.Length == 0) continue;
                var correct = preset.GetCandidate(preset.CorrectChannelIndex);
                if (correct == null || (correct.HasSpur || correct.DistortionPercent > 15f) != harder) continue;
                if (other != null && preset != null
                    && preset.CorrectChannelIndex == other.CorrectChannelIndex
                    && preset.ReferenceWaveform == other.ReferenceWaveform
                    && Mathf.Approximately(preset.TargetFrequency, other.TargetFrequency)
                    && Mathf.Approximately(preset.TargetPhase, other.TargetPhase)) continue;
                if (UnityEngine.Random.Range(0, ++candidates) == 0) selected = index;
            }
            return selected >= 0 ? selected : UnityEngine.Random.Range(0, count);
        }

        private static int NewRelayAttemptSeed()
        {
            int seed = UnityEngine.Random.Range(1, int.MaxValue);
            return seed == 0 ? 1 : seed;
        }

        private void RerollRelayBFindAuthoritative(RelaySlot slot, RelayBController controller, int failedChannel)
        {
            int oldPreset = slot == RelaySlot.RelayB_1 ? RelayB1PresetIndex : RelayB2PresetIndex;
            int newPreset = ChooseRelayBPreset(controller, controller, oldPreset, slot == RelaySlot.RelayB_2);
            int seed = 0;
            var preview = new RelayBSignalSimulation();
            for (int attempt = 0; attempt < 64; attempt++)
            {
                seed = NewRelayAttemptSeed();
                preview.Initialize(controller.Config, newPreset, true, seed);
                if (preview.GetCurrentPreset().CorrectChannelIndex != failedChannel) break;
            }
            controller.ApplyAuthoritativeAttempt(newPreset, seed);
            var snapshot = controller.Snapshot;
            if (slot == RelaySlot.RelayB_1)
            {
                RelayB1PresetIndex = newPreset;
                RelayB1AttemptSeed = seed;
                RelayB1Channel = -1;
                RelayB1Frequency = snapshot.CurrentFrequency;
                RelayB1Phase = snapshot.CurrentPhase;
                RelayB1Scanned = false;
                RelayB1Slot1 = RelayB1Slot2 = 0;
                RelayB1Tested = false;
                RelayB1CleanSeed = 0;
                RelayB1Synchronizing = false;
                RelayB1SyncProgress = 0f;
                RelayB1DriftActive = RelayB1DriftWarning = false;
            }
            else
            {
                RelayB2PresetIndex = newPreset;
                RelayB2AttemptSeed = seed;
                RelayB2Channel = -1;
                RelayB2Frequency = snapshot.CurrentFrequency;
                RelayB2Phase = snapshot.CurrentPhase;
                RelayB2Scanned = false;
                RelayB2Slot1 = RelayB2Slot2 = 0;
                RelayB2Tested = false;
                RelayB2CleanSeed = 0;
                RelayB2Synchronizing = false;
                RelayB2SyncProgress = 0f;
                RelayB2DriftActive = RelayB2DriftWarning = false;
            }
        }

        private Zone2MissionDirector _resolvedZone2Director;

        private bool TryGetZone2Director(out Zone2MissionDirector director)
        {
            director = Zone2MissionDirector.Instance;
            if (director == null) return false;
            if (_resolvedZone2Director != director)
            {
                director.ResolveReferences();
                _resolvedZone2Director = director;
            }
            return true;
        }

        private bool TryGetRelayTarget(RelaySlot slot, out Component target)
        {
            target = null;
            if (!IsValidRelaySlot(slot) || !TryGetZone2Director(out var director)) return false;
            target = slot switch
            {
                RelaySlot.RelayA_1 => director.RelayA1,
                RelaySlot.RelayA_2 => director.RelayA2,
                RelaySlot.RelayB_1 => director.RelayB1,
                RelaySlot.RelayB_2 => director.RelayB2,
                _ => null,
            };
            return target != null;
        }

        private bool TryGetDistributionPanelTarget(int panelIndex, out Component panel)
        {
            panel = null;
            if ((panelIndex != 0 && panelIndex != 1) || !TryGetZone2Director(out var director)) return false;
            var panelUi = panelIndex == 0 ? director.DistributionPanel1 : director.DistributionPanel2;
            if (panelUi == null) return false;
            panel = panelUi.GetComponentInParent<PowerPuzzleStation>() ?? (Component)panelUi;
            return panel != null;
        }

        private bool TryValidateZone2Requester(PlayerRef requester, Component target, float maxDistance)
        {
            return ValidateZone2Requester(requester, target, maxDistance) == Zone2NetworkCommandResult.Accepted;
        }

        private Zone2NetworkCommandResult ValidateZone2Requester(PlayerRef requester, Component target, float maxDistance)
        {
            if (target == null || !target.gameObject.activeInHierarchy)
                return Zone2NetworkCommandResult.InvalidTarget;
            if (!requester.IsRealPlayer || Runner == null
                || !Runner.TryGetPlayerObject(requester, out var playerObject)
                || playerObject == null || !playerObject.IsValid || playerObject.InputAuthority != requester
                || !TryResolveActivePlayer(requester, out _)) return Zone2NetworkCommandResult.InvalidRequester;

            if (playerObject.TryGetComponent<NetworkPlayerMovement>(out var movement)
                && movement.IsZone2InteractionDisrupted)
                return Zone2NetworkCommandResult.InvalidRequester;

            Vector3 requesterPosition = playerObject.transform.position;
            float closestSqrDistance;
            if (target is Collider requiredCollider)
            {
                if (!TryGetInteractionDistanceSquared(requiredCollider, requesterPosition, out closestSqrDistance))
                    return Zone2NetworkCommandResult.InvalidTarget;
            }
            else
            {
                var colliders = target.GetComponentsInChildren<Collider>(true);
                closestSqrDistance = float.PositiveInfinity;
                foreach (var targetCollider in colliders)
                {
                    if (TryGetInteractionDistanceSquared(targetCollider, requesterPosition, out var sqrDistance))
                        closestSqrDistance = Mathf.Min(closestSqrDistance, sqrDistance);
                }

                // Some legacy interaction anchors are authored without colliders.
                if (colliders.Length == 0)
                    closestSqrDistance = (target.transform.position - requesterPosition).sqrMagnitude;
                else if (!float.IsFinite(closestSqrDistance))
                    return Zone2NetworkCommandResult.InvalidTarget;
            }
            float distance = Mathf.Max(0.1f, maxDistance);
            return float.IsFinite(closestSqrDistance) && closestSqrDistance <= distance * distance
                ? Zone2NetworkCommandResult.Accepted
                : Zone2NetworkCommandResult.OutOfRange;
        }

        private static bool TryGetInteractionDistanceSquared(Collider collider, Vector3 position, out float distance)
        {
            distance = float.PositiveInfinity;
            if (!collider || !collider.enabled || !collider.gameObject.activeInHierarchy
                || !(collider is BoxCollider or SphereCollider or CapsuleCollider
                    || collider is MeshCollider { convex: true } mesh && mesh.sharedMesh)
                || !float.IsFinite(position.sqrMagnitude))
                return false;

            Vector3 size = collider.bounds.size;
            if (!float.IsFinite(size.sqrMagnitude) || size.x <= 0f || size.y <= 0f || size.z <= 0f)
                return false;

            distance = (collider.ClosestPoint(position) - position).sqrMagnitude;
            return float.IsFinite(distance);
        }

        private bool TryValidateRelayCommand(PlayerRef requester, RelaySlot slot, out Component target)
        {
            target = null;
            if (!Object.HasStateAuthority || IsEnded || CurrentPhase != NetworkMatchPhase.Zone2Objective
                || Zone2Stage != Zone2MissionStage.RepairRelays || !IsValidRelaySlot(slot)
                || (RelayCompletionMask & (1 << (int)slot)) != 0
                || !TryGetRelayTarget(slot, out target)) return false;
            return TryValidateZone2Requester(requester, target, _zone2InteractionDistance);
        }

        private void ReleaseInvalidRelayOperatorsAuthoritative()
        {
            if (Object == null || !Object.HasStateAuthority)
            {
                return;
            }

            bool changed = false;

            for (int index = 0; index < 4; index++)
            {
                var slot = (RelaySlot)index;
                var currentOperator = GetRelayOperator(slot);

                if (currentOperator.IsNone)
                {
                    continue;
                }

                bool relayStillAvailable =
                    CurrentPhase == NetworkMatchPhase.Zone2Objective
                    && Zone2Stage == Zone2MissionStage.RepairRelays
                    && (RelayCompletionMask & (1 << index)) == 0;

                bool operatorStillValid = false;

                if (relayStillAvailable
                    && TryGetRelayTarget(
                        slot,
                        out var target))
                {
                    operatorStillValid =
                        ValidateZone2Requester(
                            currentOperator,
                            target,
                            _zone2InteractionDistance)
                        == Zone2NetworkCommandResult.Accepted;
                }

                if (operatorStillValid)
                {
                    continue;
                }

                SetRelayOperator(
                    slot,
                    PlayerRef.None);

                changed = true;
            }

            if (changed)
            {
                HandleReplicatedStateChanged();
            }
        }

        public void ReconcileAfterHostMigrationAuthoritative()
        {
            if (Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority
                || Runner == null
                || !Runner.IsRunning
                || !NetworkBootstrap.IsHostMigrationResumeActive)
            {
                return;
            }

            if (CurrentPhase == NetworkMatchPhase.Zone2Objective
                && Zone2RelayRuntimeInitialized
                && !_hostMigrationZone2RestorePending)
            {
                _hostMigrationZone2RestorePending = true;
                _hostMigrationZone2RestoreStartedAt = Time.unscaledTime;
                _hostMigrationZone2RestoreTimeoutLogged = false;
                RuntimeLog.Log(RuntimeLogCategory.MatchState,
                    "[MatchState] HM_ZONE2_REHYDRATE_PENDING|source=Reconcile");
            }

            var changed = false;
            var releasedRelayOperators = 0;
            var restoredSecurityHoldLeases = 0;
            var releasedSecurityHoldOperators = 0;

            // Relay ownership is replicated, but a player that did not
            // migrate as an active participant must not keep the machine
            // locked on the new Host.
            for (var index = 0; index < 4; index++)
            {
                var slot =
                    (RelaySlot)index;

                var relayOperator =
                    GetRelayOperator(slot);

                if (!relayOperator.IsRealPlayer)
                {
                    continue;
                }

                if (TryResolveActivePlayer(
                        relayOperator,
                        out _))
                {
                    continue;
                }

                SetRelayOperator(
                    slot,
                    PlayerRef.None);

                releasedRelayOperators++;
                changed = true;
            }

            // Security Hold participants are replicated but their short
            // refresh leases are host-local. Restore the lease for active
            // participants; remove disconnected/dead participants.
            for (var index = 0; index < 4; index++)
            {
                var participant =
                    GetSecurityHoldParticipant(index);

                if (!participant.IsRealPlayer)
                {
                    _securityHoldLeases[index] =
                        TickTimer.None;

                    continue;
                }

                if (TryResolveActivePlayer(
                        participant,
                        out _))
                {
                    _securityHoldLeases[index] =
                        TickTimer.CreateFromSeconds(
                            Runner,
                            1.25f);

                    restoredSecurityHoldLeases++;
                    continue;
                }

                SetSecurityHoldParticipant(
                    index,
                    PlayerRef.None);

                releasedSecurityHoldOperators++;
                changed = true;
            }

            if (Zone2Stage == Zone2MissionStage.SecurityHold
                && SecurityHoldParticipantCount == 0
                && !SecurityHoldCompleted)
            {
                Zone2Stage =
                    Zone2MissionStage.SecurityHoldReady;

                changed = true;
            }

            // Zone 3 push ownership may point at the old Host.
            if (Zone3Pusher.IsRealPlayer
                && !TryResolveActivePlayer(
                    Zone3Pusher,
                    out _))
            {
                Zone3Pusher =
                    PlayerRef.None;

                changed = true;
            }

            // Refuel timer is replicated. Its short anti-stale lease is
            // local to the old authority, so recreate it on the new Host.
            if (Zone3RefuelOperator.IsRealPlayer)
            {
                if (TryResolveActivePlayer(
                        Zone3RefuelOperator,
                        out _))
                {
                    _zone3RefuelLease =
                        TickTimer.CreateFromSeconds(
                            Runner,
                            0.75f);
                }
                else
                {
                    Zone3RefuelOperator =
                        PlayerRef.None;

                    Zone3RefuelTimer =
                        TickTimer.None;

                    _zone3RefuelLease =
                        TickTimer.None;

                    changed = true;
                }
            }
            else
            {
                _zone3RefuelLease =
                    TickTimer.None;
            }

            // Same rule for Emergency Power Transfer.
            if (Zone3ChargeOperator.IsRealPlayer)
            {
                if (TryResolveActivePlayer(
                        Zone3ChargeOperator,
                        out _))
                {
                    _zone3ChargeLease =
                        TickTimer.CreateFromSeconds(
                            Runner,
                            1.25f);
                }
                else
                {
                    Zone3ChargeOperator =
                        PlayerRef.None;

                    _zone3ChargeLease =
                        TickTimer.None;

                    _zone3ChargeNoiseTimer =
                        TickTimer.None;

                    changed = true;
                }
            }
            else
            {
                _zone3ChargeLease =
                    TickTimer.None;

                _zone3ChargeNoiseTimer =
                    TickTimer.None;
            }

            // Zone3ConvoyController is scene-local authoritative runtime.
            // Seed it from the replicated NetworkMatchState before the
            // promoted Host starts ticking the convoy.
            var zone3 =
                Zone3MissionDirector.Instance;

            if (zone3 != null
                && zone3.Convoy != null
                && Zone3ConvoyInitialized)
            {
                zone3.Convoy.ApplyReplicatedState(
                    Zone3ConvoyInitialized,
                    Zone3FuelPointsRemaining,
                    (Zone3ConvoyRoutePoint)
                        Zone3ConvoyCurrentPoint,
                    (Zone3ConvoyRoutePoint)
                        Zone3ConvoyTargetPoint,
                    Zone3ConvoyRouteLocked,
                    Zone3ConvoyWaitingForRoute);

                zone3.Convoy.ApplyReplicatedPose(
                    Zone3FrigatePosition,
                    Zone3FrigateRotation);
            }

            if (changed)
            {
                HandleReplicatedStateChanged();
            }

            RuntimeLog.Log(
                RuntimeLogCategory.MatchState,
                $"[MatchState] Host Migration InMatch reconciliation complete. Phase={CurrentPhase}, RelayReleased={releasedRelayOperators}, SecurityLeases={restoredSecurityHoldLeases}, SecurityReleased={releasedSecurityHoldOperators}, Zone3Pusher={Zone3Pusher}, RefuelOperator={Zone3RefuelOperator}, ChargeOperator={Zone3ChargeOperator}.");
        }
        public void ReleasePlayerOperationsAuthoritative(PlayerRef player)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority || !player.IsRealPlayer) return;
            bool changed = false;
            for (int index = 0; index < 4; index++)
            {
                var slot = (RelaySlot)index;
                if (GetRelayOperator(slot) != player) continue;
                SetRelayOperator(slot, PlayerRef.None);
                changed = true;
            }
            if (RemoveSecurityHoldParticipant(player)) changed = true;
            if (Zone3ChargeOperator == player)
            {
                Zone3ChargeOperator = PlayerRef.None;
                _zone3ChargeLease = TickTimer.None;
                _zone3ChargeNoiseTimer = TickTimer.None;
                changed = true;
            }
            if (changed) HandleReplicatedStateChanged();
        }

        public bool InterruptZone2OperationsAuthoritative(PlayerRef player)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority
                || !player.IsRealPlayer || CurrentPhase != NetworkMatchPhase.Zone2Objective) return false;
            bool changed = false;
            for (int index = 0; index < 4; index++)
            {
                var slot = (RelaySlot)index;
                if (GetRelayOperator(slot) != player) continue;
                SetRelayOperator(slot, PlayerRef.None);
                changed = true;
            }
            if (RemoveSecurityHoldParticipant(player)) changed = true;
            if (changed) HandleReplicatedStateChanged();
            return changed;
        }

        private bool ClaimRelayOperator(PlayerRef requester, RelaySlot slot)
        {
            var current = GetRelayOperator(slot);
            if (!current.IsNone && current != requester) return false;
            if (current.IsNone) SetRelayOperator(slot, requester);
            return true;
        }

        private PlayerRef GetRelayOperator(RelaySlot slot) => slot switch
        {
            RelaySlot.RelayA_1 => RelayA1Operator,
            RelaySlot.RelayA_2 => RelayA2Operator,
            RelaySlot.RelayB_1 => RelayB1Operator,
            RelaySlot.RelayB_2 => RelayB2Operator,
            _ => PlayerRef.None,
        };

        private void SetRelayOperator(RelaySlot slot, PlayerRef player)
        {
            switch (slot)
            {
                case RelaySlot.RelayA_1: RelayA1Operator = player; break;
                case RelaySlot.RelayA_2: RelayA2Operator = player; break;
                case RelaySlot.RelayB_1: RelayB1Operator = player; break;
                case RelaySlot.RelayB_2: RelayB2Operator = player; break;
            }
        }

        private void SetRelayActiveState(RelaySlot slot, bool active)
        {
            switch (slot)
            {
                case RelaySlot.RelayA_1:
                case RelaySlot.RelayA_2:
                    if (!active && TryGetRelayTarget(slot, out var target) && target is RelayAController relayA)
                    {
                        relayA.EmergencyStop();
                        CaptureRelayACircuitState(slot, relayA);
                    }
                    break;
                case RelaySlot.RelayB_1: RelayB1Synchronizing = active; break;
                case RelaySlot.RelayB_2: RelayB2Synchronizing = active; break;
            }
        }

        private bool IsObjectiveNoiseSilenced(Vector3 worldPosition)
        {
            if (Runner == null)
            {
                return false;
            }

            foreach (PlayerRef player in Runner.ActivePlayers)
            {
                if (!Runner.TryGetPlayerObject(player, out var playerObject)
                    || playerObject == null
                    || !playerObject.IsValid
                    || !playerObject.TryGetComponent<NetworkPlayerInteractor>(
                        out var interactor))
                {
                    continue;
                }

                if (interactor.IsCoreStabilizerCovering(worldPosition))
                {
                    return true;
                }
            }

            return false;
        }

        private void EmitRelayRepairNoiseAuthoritative()
        {
            if (!RelayNoiseCatalog.TryGetDefinition(
                    RuntimeNoiseType.MACHINE_REPAIR,
                    out var definition)
                || definition.PulseInterval <= TimeSpan.Zero)
            {
                return;
            }

            EmitRelayRepairNoise(
                RelaySlot.RelayA_1,
                RelayA1Operator,
                RelayA1CircuitPhase == (byte)RelayACircuitPhase.Testing || RelayA1Stabilization.Running,
                ref _relayA1NoiseTimer,
                ref _relayA1NoiseSequence,
                definition.PulseInterval);
            EmitRelayRepairNoise(
                RelaySlot.RelayA_2,
                RelayA2Operator,
                RelayA2CircuitPhase == (byte)RelayACircuitPhase.Testing || RelayA2Stabilization.Running,
                ref _relayA2NoiseTimer,
                ref _relayA2NoiseSequence,
                definition.PulseInterval);
            EmitRelayRepairNoise(
                RelaySlot.RelayB_1,
                RelayB1Operator,
                RelayB1Synchronizing,
                ref _relayB1NoiseTimer,
                ref _relayB1NoiseSequence,
                definition.PulseInterval);
            EmitRelayRepairNoise(
                RelaySlot.RelayB_2,
                RelayB2Operator,
                RelayB2Synchronizing,
                ref _relayB2NoiseTimer,
                ref _relayB2NoiseSequence,
                definition.PulseInterval);
            for (int index = 0; index < 4; index++)
            {
                var slot = (RelaySlot)index;
                var actor = GetRelayOperator(slot);
                bool overloaded = TryGetRelayTarget(slot, out var target)
                    && (target is RelayAController relayA
                        && relayA.CircuitSnapshot.Phase == RelayACircuitPhase.Failed
                        && relayA.CircuitSnapshot.FaultPowered
                        || target is RelayBController relayB
                        && (relayB.Snapshot.Status == RelayBStatus.DriftWarning
                            || relayB.Snapshot.Status == RelayBStatus.SignalMismatch
                            || relayB.Snapshot.Status == RelayBStatus.ConnectionLost));
                if (!overloaded || !actor.IsRealPlayer)
                {
                    _relayOverloadNoiseTimers[index] = TickTimer.None;
                    continue;
                }
                EmitObjectiveNoisePulse(RuntimeNoiseType.MACHINE_OVERLOAD, actor,
                    target.transform.position, $"relay-overload:{slot}",
                    ref _relayOverloadNoiseTimers[index], ref _relayOverloadNoiseSequences[index]);
            }
        }

        private void EmitRelayInteractionNoiseAuthoritative(
            PlayerRef actor,
            RelaySlot slot,
            Component target)
        {
            if (!actor.IsRealPlayer
                || target == null
                || IsObjectiveNoiseSilenced(target.transform.position)
                || MatchAuthorityRuntime.Instance == null
                || MatchAuthorityRuntime.Instance.MatchId == Guid.Empty)
            {
                return;
            }

            var authority = MatchAuthorityRuntime.Instance;
            var sequence = slot switch
            {
                RelaySlot.RelayA_1 => ++_relayA1NoiseSequence,
                RelaySlot.RelayA_2 => ++_relayA2NoiseSequence,
                RelaySlot.RelayB_1 => ++_relayB1NoiseSequence,
                RelaySlot.RelayB_2 => ++_relayB2NoiseSequence,
                _ => 0,
            };
            if (sequence <= 0)
            {
                return;
            }

            var key = new RuntimeNoiseSourceOccurrenceKey(
                $"relay-interaction:{authority.MatchId:D}:{slot}",
                sequence);
            var noiseService = HostRuntimeNoiseService.EnsureExists(authority);
            if (!noiseService.TryAccept(
                    actor,
                    RuntimeNoiseType.INTERACTION,
                    key,
                    target.transform.position,
                    out _))
            {
                switch (slot)
                {
                    case RelaySlot.RelayA_1: _relayA1NoiseSequence--; break;
                    case RelaySlot.RelayA_2: _relayA2NoiseSequence--; break;
                    case RelaySlot.RelayB_1: _relayB1NoiseSequence--; break;
                    case RelaySlot.RelayB_2: _relayB2NoiseSequence--; break;
                }
            }
        }

        private void EmitRelayRepairNoise(
            RelaySlot slot,
            PlayerRef operatorPlayer,
            bool active,
            ref TickTimer pulseTimer,
            ref long sequence,
            TimeSpan pulseInterval)
        {
            if (!active
                || !operatorPlayer.IsRealPlayer
                || !TryGetRelayTarget(slot, out var target)
                || !TryValidateZone2Requester(
                    operatorPlayer,
                    target,
                    _zone2InteractionDistance))
            {
                if (!active || !operatorPlayer.IsRealPlayer)
                {
                    pulseTimer = TickTimer.None;
                }

                return;
            }

            if (IsObjectiveNoiseSilenced(target.transform.position))
            {
                pulseTimer = TickTimer.None;
                return;
            }

            if (!pulseTimer.ExpiredOrNotRunning(Runner))
            {
                return;
            }

            pulseTimer = TickTimer.CreateFromSeconds(
                Runner,
                (float)pulseInterval.TotalSeconds);

            var authority = MatchAuthorityRuntime.Instance;
            if (authority == null || authority.MatchId == Guid.Empty)
            {
                return;
            }

            var noiseService = HostRuntimeNoiseService.EnsureExists(authority);
            var nextSequence = sequence == long.MaxValue ? 1 : sequence + 1;
            var key = new RuntimeNoiseSourceOccurrenceKey(
                $"relay-repair:{authority.MatchId:D}:{slot}",
                nextSequence);

            if (noiseService.TryAccept(
                    operatorPlayer,
                    RuntimeNoiseType.MACHINE_REPAIR,
                    key,
                    target.transform.position,
                    out _))
            {
                sequence = nextSequence;
            }
        }

        private void EmitSecurityHoldNoiseAuthoritative()
        {
            if (Zone2Stage != Zone2MissionStage.SecurityHold || SecurityHoldParticipantCount == 0
                || !TryGetZone2Director(out var director) || director.SecurityTerminal == null)
            {
                _securityHoldNoiseTimer = TickTimer.None;
                return;
            }

            var actor = SecurityHoldOperator;
            if (actor.IsNone) actor = SecurityHoldOperator2;
            if (actor.IsNone) actor = SecurityHoldOperator3;
            if (actor.IsNone) actor = SecurityHoldOperator4;
            EmitObjectiveNoisePulse(RuntimeNoiseType.TERMINAL_DOWNLOAD, actor,
                director.SecurityTerminal.transform.position, "terminal-download",
                ref _securityHoldNoiseTimer, ref _securityHoldNoiseSequence);
        }

        private Zone3FuelSupply _zone3FuelSupply;
        private void EmitFrigatePushNoiseAuthoritative(Zone3MissionDirector zone3)
        {
            // Convoy mode: emit noise while convoy is actually moving, not just when physically pushed.
            bool convoyMoving = zone3.Convoy != null && zone3.Convoy.IsMoving;
            bool legacyPushing = zone3.Convoy == null && zone3.Frigate != null && zone3.Frigate.IsBeingPushed;
            if (CurrentPhase != NetworkMatchPhase.Zone3PushFrigate || (!convoyMoving && !legacyPushing))
            {
                _frigateNoiseTimer = TickTimer.None;
                _hasFrigateNoisePose = false;
                return;
            }

            Vector3 position = zone3.FrigatePosition;
            Quaternion rotation = zone3.Convoy != null
                ? zone3.Convoy.transform.rotation
                : (zone3.Frigate != null ? zone3.Frigate.transform.rotation : Quaternion.identity);
            bool hasMotion = false;
            if (_hasFrigateNoisePose)
            {
                float linearDeltaSqr = (position - _lastFrigateNoisePosition).sqrMagnitude;
                float angularDelta = Quaternion.Angle(rotation, _lastFrigateNoiseRotation);
                hasMotion = linearDeltaSqr >= FrigateNoiseLinearMotionThreshold * FrigateNoiseLinearMotionThreshold
                    || angularDelta >= FrigateNoiseAngularMotionThreshold;
            }

            _lastFrigateNoisePosition = position;
            _lastFrigateNoiseRotation = rotation;
            _hasFrigateNoisePose = true;

            if (!hasMotion)
            {
                _frigateNoiseTimer = TickTimer.None;
                return;
            }

            // Use Zone3Pusher or first available real player as convoy noise actor.
            PlayerRef actor = Zone3Pusher.IsRealPlayer ? Zone3Pusher : PlayerRef.None;
            if (!actor.IsRealPlayer && Runner != null)
            {
                foreach (var p in Runner.ActivePlayers)
                {
                    if (p.IsRealPlayer) { actor = p; break; }
                }
            }
            if (!actor.IsRealPlayer) return;
            EmitObjectiveNoisePulse(RuntimeNoiseType.VEHICLE_PUSH, actor,
                position, "frigate-push", ref _frigateNoiseTimer,
                ref _frigateNoiseSequence);
        }

        private void EmitObjectiveNoisePulse(RuntimeNoiseType type, PlayerRef actor,
            Vector3 position, string stream, ref TickTimer timer, ref long sequence)
        {
            if (IsObjectiveNoiseSilenced(position))
            {
                timer = TickTimer.None;
                return;
            }

            if (!actor.IsRealPlayer || !timer.ExpiredOrNotRunning(Runner)
                || !RelayNoiseCatalog.TryGetDefinition(type, out var definition)) return;
            var authority = MatchAuthorityRuntime.Instance;
            if (authority == null || authority.MatchId == Guid.Empty) return;

            timer = TickTimer.CreateFromSeconds(Runner, (float)definition.PulseInterval.TotalSeconds);
            var nextSequence = sequence == long.MaxValue ? 1 : sequence + 1;
            var key = new RuntimeNoiseSourceOccurrenceKey(
                $"{stream}:{authority.MatchId:D}", nextSequence);
            if (HostRuntimeNoiseService.EnsureExists(authority).TryAccept(actor, type, key,
                    position, out _)) sequence = nextSequence;
        }

        private void EmitZone3PowerSurgeNoiseAuthoritative(PlayerRef actor, Vector3 position)
        {
            if (IsObjectiveNoiseSilenced(position))
            {
                return;
            }

            var authority = MatchAuthorityRuntime.Instance;
            if (!actor.IsRealPlayer || authority == null || authority.MatchId == Guid.Empty) return;
            long sequence = _zone3ChargeNoiseSequence == long.MaxValue ? 1 : _zone3ChargeNoiseSequence + 1;
            var key = new RuntimeNoiseSourceOccurrenceKey(
                $"zone3-power-surge:{authority.MatchId:D}", sequence);
            if (HostRuntimeNoiseService.EnsureExists(authority).TryAccept(actor,
                    RuntimeNoiseType.POWER_SURGE, key, position, out _))
                _zone3ChargeNoiseSequence = sequence;
        }

        private static bool IsValidRelaySlot(RelaySlot slot) => (int)slot >= 0 && (int)slot <= 3;
        private static bool IsRelayASlot(RelaySlot slot) => slot == RelaySlot.RelayA_1 || slot == RelaySlot.RelayA_2;
        private static bool IsRelayBSlot(RelaySlot slot) => slot == RelaySlot.RelayB_1 || slot == RelaySlot.RelayB_2;
        private bool HasValidNetworkObject() => Object != null && Object.IsValid && Runner != null;

        private bool TryGetLocalRequester(out PlayerRef requester)
        {
            requester = Runner != null ? Runner.LocalPlayer : PlayerRef.None;
            return requester.IsRealPlayer;
        }

        private bool TryResolveActivePlayer(PlayerRef player, out NetworkPlayerLifeState lifeState)
        {
            lifeState = null;
            return IsGameplayReleased && player.IsRealPlayer
                && Runner.TryGetPlayerObject(player, out var playerObject)
                && playerObject != null
                && playerObject.IsValid
                && playerObject.InputAuthority == player
                && playerObject.TryGetComponent<LobbyPlayerState>(out var lobbyState)
                && lobbyState.IsGameplayPlayer
                && playerObject.TryGetComponent(out lifeState)
                && lifeState.CanInitiateAction;
        }

        
        private bool ValidateObjectiveSource(NetworkSectorBox source)
        {
            return IsGameplayReleased && Object != null
                && Object.HasStateAuthority
                && !IsEnded
                && ObjectiveSourceId.IsValid
                && source != null
                && source.Object != null
                && source.Object.IsValid
                && source.Object.HasStateAuthority
                && source.MatchStateId == Object.Id
                && IsTrackedSectorBox(source);
        }

        private bool IsTrackedSectorBox(NetworkSectorBox source)
        {
            if (source == null || source.Object == null) return false;
            var allBoxes = FindObjectsByType<NetworkSectorBox>(FindObjectsInactive.Exclude);
            for (int i = 0; i < allBoxes.Length; i++)
            {
                if (allBoxes[i] == source) return true;
            }
            return false;
        }

        private bool ValidateObjectiveSource(NetworkId sourceId)
        {
            return sourceId.IsValid
                && sourceId == ObjectiveSourceId
                && TryResolveObjectiveSource(out var source)
                && ValidateObjectiveSource(source);
        }

        private bool TryResolveObjectiveSource(out NetworkSectorBox source)
        {
            source = null;
            return ObjectiveSourceId.IsValid
                && Runner.TryFindObject(ObjectiveSourceId, out var sourceObject)
                && sourceObject != null
                && sourceObject.TryGetComponent(out source);
        }

        private void AdvancePhaseOrdinal()
        {
            PhaseOrdinal++;
            if (PhaseOrdinal == 0) PhaseOrdinal = 1;
        }

        private float Remaining(TickTimer timer)
        {
            return Runner == null ? 0f : Mathf.Max(0f, timer.RemainingTime(Runner) ?? 0f);
        }

        private string BuildKey(string occurrence)
        {
            return $"match-state:{Object.Id}:{occurrence}:{PhaseOrdinal}:{EndOrdinal}";
        }

        private static string PhaseName(NetworkMatchPhase phase)
        {
            return phase switch
            {
                NetworkMatchPhase.CoreObjective => "CORE_COLLECTION",
                NetworkMatchPhase.Zone2Objective => "ZONE_2_OBJECTIVE",
                NetworkMatchPhase.Puzzle => "POWER_PUZZLE",
                NetworkMatchPhase.SecurityHold => "SECURITY_HOLD",
                NetworkMatchPhase.FinalHunt => "FINAL_HUNT",
                NetworkMatchPhase.Zone3FindFrigate => "ZONE_3_FIND_FRIGATE",
                NetworkMatchPhase.Zone3PushFrigate => "ZONE_3_PUSH_FRIGATE",
                NetworkMatchPhase.Escape => "ESCAPE",
                _ => "MATCH_ENDED",
            };
        }

        private float CalculateObjectiveCompletion(
            NetworkMatchPhase phase,
            NetworkMatchResult result)
        {
            float cores = phase == NetworkMatchPhase.CoreObjective
                && TryGetObjectiveProgress(out int current, out int required) && required > 0
                    ? current / (float)required : 0f;
            float security = (SecurityTerminalDiscovered ? .1f : 0f)
                + .6f * CompletedRelayCount / 4f + .2f * SecurityHoldProgress01
                + (RestoreMainPowerCompleted ? .1f : 0f);
            float transport;
            var flooded = FloodedMapMission.Instance;
            if (flooded)
            {
                float charge = phase == NetworkMatchPhase.Zone3FindFrigate
                    ? Mathf.Clamp01(Zone3ChargeAccumulatedSeconds / Mathf.Max(1f, flooded.ChargeSeconds)) : 1f;
                float escort = FloodedEscortArrived ? 1f : flooded.Route != null && flooded.Route.Length > 0
                    ? Mathf.Clamp01(FloodedRouteIndex / (float)flooded.Route.Length) : 0f;
                transport = .5f * charge + .5f * escort;
            }
            else
            {
                transport = (Zone3MissionDirector.Instance?.IsFrigateAtDestination == true ? .5f : 0f)
                    + .5f * Zone3ChargeProgress01;
            }
            return NetworkMatchStateRules.ObjectiveCompletion(phase, result, cores, security, transport);
        }

        private static string ReasonCode(NetworkMatchEndReason reason)
        {
            return reason switch
            {
                NetworkMatchEndReason.PlayerEscaped => "TEAM_ESCAPED",
                NetworkMatchEndReason.ObjectiveCompleted => "OBJECTIVE_COMPLETED",
                NetworkMatchEndReason.AllPlayersEliminated => "TEAM_ELIMINATED",
                // The telemetry contract only accepts these three terminal reason codes.
                // Precise timeout semantics remain replicated in NetworkMatchEndReason.
                NetworkMatchEndReason.MatchTimeout => "MATCH_ABORTED",
                NetworkMatchEndReason.EscapeTimeout => "MATCH_ABORTED",
                _ => "MATCH_ABORTED",
            };
        }

        private void ResolveLegacyPresentation()
        {
            if (_legacyMatchFlow == null) _legacyMatchFlow = FindAnyObjectByType<MatchFlowController>();
            if (_legacyEscapeCountdown == null)
            {
                _legacyEscapeCountdown = FindAnyObjectByType<EscapeDoorCountdown>();
            }
            _legacyMatchFlow?.SetNetworkAuthorityPresentationOnly(true);
            _legacyEscapeCountdown?.SetNetworkAuthorityPresentationOnly(true);
        }

        private void ApplyPresentation(bool notifyListeners)
        {
            ResolveLegacyPresentation();
            _legacyMatchFlow?.ApplyAuthoritativeSnapshot(
                CurrentPhase,
                Status,
                Result,
                PowerAuthorizationCode.ToString(),
                SecurityHoldCompleted,
                PowerPuzzleCompleted,
                RestoreMainPowerCompleted);
            _legacyEscapeCountdown?.ApplyAuthoritativeSnapshot(
                CurrentPhase == NetworkMatchPhase.FinalHunt || CurrentPhase == NetworkMatchPhase.Escape,
                IsEscapeTimerRunning,
                IsEnded && Result == NetworkMatchResult.Win,
                EscapeRemainingSeconds);

            if (Zone2MissionDirector.Instance != null)
            {
                Zone2MissionDirector.Instance.OnAuthoritativeStateChanged(
                    Zone2Stage,
                    RelayCompletionMask,
                    SecurityTerminalDiscovered,
                    SecurityHoldCompleted,
                    ZoneDoorsUnlocked,
                    PowerAuthorizationCode.ToString());
            }

            if (notifyListeners) StateChanged?.Invoke(this);
        }

        private void HandleReplicatedStateChanged()
        {
            ResultSession.Capture(this);
            if (Object == null || !Object.HasStateAuthority)
            {
                TryPublishReplicatedScenarioConfigToRegistry();
            }
            else
            {
                RequestMissionSnapshotCheckpointIfChanged();
            }
            ApplyPresentation(notifyListeners: true);
        }

        // Capture durable objective milestones without uploading a snapshot on
        // every Relay simulation tick or every frame of convoy movement.
        private void RequestMissionSnapshotCheckpointIfChanged()
        {
            var bootstrap = NetworkBootstrap.Instance;
            if (Object == null || !Object.HasStateAuthority || Runner == null
                || !Runner.IsRunning || !Runner.IsServer
                || NetworkBootstrap.IsHostMigrationResumeActive
                || bootstrap == null || bootstrap.Runner != Runner)
            {
                return;
            }

            string key = $"{Status}|{CurrentPhase}|{PhaseOrdinal}|{Zone2Stage}|{RelayCompletionMask}|{SecurityTerminalDiscovered}|{SecurityHoldCompleted}|{ZoneDoorsUnlocked}|{PowerPuzzleCompleted}|{RestoreMainPowerCompleted}|{Zone3ConvoyInitialized}|{Zone3FuelPointsRemaining}|{Zone3ConvoyCurrentPoint}|{Zone3ConvoyTargetPoint}|{Zone3ConvoyRouteLocked}|{Zone3ConvoyWaitingForRoute}|{EndOrdinal}";
            if (string.Equals(_lastMissionCheckpointKey, key, StringComparison.Ordinal))
            {
                return;
            }

            _lastMissionCheckpointKey = key;
            string reason = $"mission-progress:{CurrentPhase}:{PhaseOrdinal}";
            bootstrap.RequestHostMigrationSnapshotCheckpoint(reason);
            RuntimeLog.Log(RuntimeLogCategory.MatchState,
                $"[MatchState] HM_MISSION_CHECKPOINT_REQUEST|phase={CurrentPhase}|ordinal={PhaseOrdinal}|zone2Stage={Zone2Stage}|relayMask={RelayCompletionMask}|convoyFuel={Zone3FuelPointsRemaining}|reason={reason}");
        }

        private void OpenScenarioDecisionWindow(
            ScenarioDecisionPoint decisionPoint,
            string phaseContext)
        {
            _scenarioDecisionWindowOpen = true;
            _scenarioDecisionWindowPoint = decisionPoint;
            _scenarioDecisionWindowPhaseContext =
                phaseContext ?? string.Empty;
        }

        private void CloseScenarioDecisionWindow()
        {
            _scenarioDecisionWindowOpen = false;
            _scenarioDecisionWindowPhaseContext =
                string.Empty;
        }

        private bool IsScenarioDecisionWindowOpen(
            ScenarioDecisionPoint decisionPoint,
            string phaseContext)
        {
            if (!_scenarioDecisionWindowOpen
                || _scenarioDecisionWindowPoint != decisionPoint
                || !string.Equals(
                    _scenarioDecisionWindowPhaseContext,
                    phaseContext ?? string.Empty,
                    StringComparison.Ordinal)
                || Status != NetworkMatchStatus.Running)
            {
                return false;
            }

            switch (decisionPoint)
            {
                case ScenarioDecisionPoint.PreMatch:
                    return CurrentPhase == NetworkMatchPhase.CoreObjective
                           && ScenarioConfigRevision == 0;

                case ScenarioDecisionPoint.AllowedPhaseBoundary:
                    return CurrentPhase == NetworkMatchPhase.Puzzle
                           || CurrentPhase == NetworkMatchPhase.SecurityHold;

                case ScenarioDecisionPoint.FinalHuntSetup:
                    return CurrentPhase == NetworkMatchPhase.FinalHunt
                           && !EscapeTimer.IsRunning;

                default:
                    return false;
            }
        }

        private ScenarioResolutionEngineResult ValidateScenarioPrecommit(
            ScenarioResolutionEngineResult result,
            Guid matchId,
            ScenarioResolutionMode mode,
            ScenarioDecisionPoint decisionPoint,
            string phaseContext,
            string experimentCondition)
        {
            if (result == null)
            {
                throw new ArgumentNullException(nameof(result));
            }

            if (!result.ShouldApplyConfig)
            {
                return result;
            }

            if (!IsScenarioDecisionWindowOpen(
                    decisionPoint,
                    phaseContext))
            {
                return result.WithPrecommitRejection(
                    AEDReasonCodes.DecisionWindowClosed);
            }

            var scenarioRuntime =
                ScenarioConfigAuthorityRuntime.EnsureExists();
            var currentBase =
                decisionPoint == ScenarioDecisionPoint.PreMatch
                    ? FixedDirector.CreateFixedBaseline(LobbyMapCatalog.TelemetryMapId(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name))
                    : scenarioRuntime.CurrentAppliedScenarioConfig;

            if (currentBase == null
                || !FixedDirector.MatchesBaseRef(
                    result.CapturedBaseRef,
                    currentBase,
                    decisionPoint))
            {
                return result.WithPrecommitRejection(
                    AEDReasonCodes.StaleBaseConfig);
            }

            var appliedConfig =
                result.Decision.AppliedConfig;

            var requiresAdaptiveInputRevalidation =
                mode == ScenarioResolutionMode.Adaptive
                && result.Decision.Result == AdaptiveDecisionResult.Applied
                && appliedConfig != null
                && appliedConfig.ConfigSource == ScenarioConfigSource.Adaptive;

            if (requiresAdaptiveInputRevalidation)
            {
                var request =
                    new ScenarioResolutionRequest(
                        result.Decision.DecisionId,
                        matchId,
                        mode,
                        decisionPoint,
                        phaseContext ?? string.Empty,
                        experimentCondition ?? string.Empty);

                if (!AdaptiveInputSnapshotRuntime.IsStillCurrent(
                        request,
                        result.CapturedAdaptiveSnapshotId,
                        result.CapturedAdaptiveSnapshotFingerprint,
                        out _))
                {
                    return result.WithPrecommitRejection(
                        AEDReasonCodes.StaleInput);
                }
            }

            return result;
        }

        private ScenarioResolutionEngineResult
            MaterializePreMatchResolvedBaseForNoChange(
                ScenarioResolutionEngineResult result,
                Guid matchId,
                ScenarioDecisionPoint decisionPoint,
                string phaseContext)
        {
            if (result == null)
            {
                throw new ArgumentNullException(
                    nameof(result));
            }

            if (decisionPoint
                    != ScenarioDecisionPoint.PreMatch
                || result.CommitDisposition
                    != ScenarioResolutionCommitDisposition.NewDecision
                || result.AttemptedDecision.Result
                    != AdaptiveDecisionResult.NoChange
                || result.AttemptedDecision.FallbackAction
                    != ScenarioFallbackAction.None
                || HasAppliedScenarioConfig
                || ScenarioConfigRevision != 0)
            {
                return result;
            }

            if (!IsScenarioDecisionWindowOpen(
                    decisionPoint,
                    phaseContext))
            {
                return result.WithPrecommitRejection(
                    AEDReasonCodes.DecisionWindowClosed);
            }

            var currentResolvedBase =
                FixedDirector.CreateFixedBaseline(LobbyMapCatalog.TelemetryMapId(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name));

            if (!FixedDirector.MatchesBaseRef(
                    result.CapturedBaseRef,
                    currentResolvedBase,
                    ScenarioDecisionPoint.PreMatch))
            {
                return result.WithPrecommitRejection(
                    AEDReasonCodes.StaleBaseConfig);
            }

            var capturedBase =
                result.CapturedBaseConfig;

            if (capturedBase == null)
            {
                return result.WithPrecommitRejection(
                    AEDReasonCodes.FallbackConfigInvalid);
            }

            var validation =
                ScenarioValidator.ValidateFixedBaseline(
                    capturedBase);

            if (!validation.IsValid)
            {
                return result.WithPrecommitRejection(
                    AEDReasonCodes.FallbackConfigInvalid);
            }

            // This is NOT FixedDirector fallback.
            // It establishes the exact zero-delta PRE_MATCH base
            // as the first durable AppliedScenarioConfig.
            ApplyScenarioConfigAuthoritative(
                capturedBase,
                matchId);

            return result;
        }

        private bool TryApplyPreMatchFixedFallbackAuthoritative(
            Guid matchId)
        {
            var fixedConfig =
                FixedDirector.CreateFixedBaseline(LobbyMapCatalog.TelemetryMapId(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name));

            var validation =
                ScenarioValidator.ValidateFixedBaseline(
                    fixedConfig);

            if (!validation.IsValid)
            {
                Debug.LogError(
                    "[AED] Fixed baseline invalid during " +
                    "PRE_MATCH fallback.");

                return false;
            }

            ApplyScenarioConfigAuthoritative(
                fixedConfig,
                matchId);

            return true;
        }

        public bool IsManagedFixedScenario(Guid matchId) =>
            Object != null && Object.IsValid && matchId != Guid.Empty && MatchAuthorityRuntime.Instance?.MatchId == matchId &&
            ScenarioConfigManaged && ScenarioConfigSourceValue == 0;

        private void ResolveScenarioConfigAuthoritative(
            ScenarioDecisionPoint decisionPoint,
            string phaseContext)
        {
            if (Object == null || !Object.HasStateAuthority)
            {
                return;
            }
            var authority = MatchAuthorityRuntime.Instance;
            // Other maps and difficulties use their own fixed settings.
            if (!MatchAuthorityRuntime.AllowsAdaptiveScenario(
                    UnityEngine.SceneManagement.SceneManager.GetActiveScene().name,
                    authority?.Difficulty ?? MatchDifficulty.Normal))
                return;

            var matchId = authority != null && authority.TryGetMatchId(out var resolvedMatchId)
                ? resolvedMatchId
                : ScenarioConfigFingerprint.DeterministicGuid("network-match-state:" + Object.Id);
            var mode = authority != null
                ? authority.RequestedScenarioResolutionMode
                : ScenarioResolutionMode.Fixed;
            var scenarioRuntime =
                ScenarioConfigAuthorityRuntime.EnsureExists();
            if (decisionPoint == ScenarioDecisionPoint.PreMatch && mode == ScenarioResolutionMode.Adaptive &&
                scenarioRuntime.TryGetStagedBackendPreMatch(matchId, out var stagedDecision, out var stagedConfig) &&
                stagedDecision.IsManaged && IsScenarioDecisionWindowOpen(decisionPoint, phaseContext))
            {
                ScenarioConfigManaged = true;
                ApplyScenarioConfigAuthoritative(stagedConfig, matchId);
                authority?.NotifyManagedPreMatchApplied(matchId, stagedDecision.config.contentWhitelistVersion);
                return;
            }
            if (decisionPoint != ScenarioDecisionPoint.PreMatch && ScenarioConfigManaged) return;
            var experimentCondition =
                authority != null
                    ? authority.ExperimentCondition
                    : string.Empty;

            var result = scenarioRuntime.Resolve(
                matchId,
                mode,
                decisionPoint,
                phaseContext,
                PhaseOrdinal,
                experimentCondition);
            if (result.ShouldApplyConfig)
            {
                result =
                    ValidateScenarioPrecommit(
                        result,
                        matchId,
                        mode,
                        decisionPoint,
                        phaseContext,
                        experimentCondition);

                if (result.ShouldApplyConfig)
                {
                    if (decisionPoint == ScenarioDecisionPoint.PreMatch &&
                        mode == ScenarioResolutionMode.Adaptive &&
                        result.CommitDisposition ==
                            ScenarioResolutionCommitDisposition.NewDecision &&
                        scenarioRuntime.TryGetStagedBackendPreMatch(
                            matchId,
                            out var backendDecision,
                            out var backendConfig))
                    {
                        ApplyScenarioConfigAuthoritative(backendConfig, matchId);

                        Debug.Log(
                            $"[AED_P8][PREMATCH_HOST_COMMIT] " +
                            $"match={matchId:D} " +
                            $"config={backendDecision.config.scenarioConfigId} " +
                            $"version={backendConfig.ScenarioConfigVersion} " +
                            $"budget={ScenarioSupportItemBudget} " +
                            $"revision={ScenarioConfigRevision}");
                    }
                    else
                    {
                        ApplyScenarioConfigAuthoritative(
                            result.Decision.AppliedConfig,
                            matchId);
                    }
                }
                else if (result.IsPrecommitRejected
                         && decisionPoint
                            == ScenarioDecisionPoint.PreMatch)
                {
                    if (!TryApplyPreMatchFixedFallbackAuthoritative(
                            matchId))
                    {
                        result =
                            result.WithPrecommitRejection(
                                AEDReasonCodes.FallbackConfigInvalid);
                    }
                }
            }

            if (!result.ShouldApplyConfig)
            {
                result =
                    MaterializePreMatchResolvedBaseForNoChange(
                        result,
                        matchId,
                        decisionPoint,
                        phaseContext);
            }

            scenarioRuntime.FinalizeResolution(
                matchId,
                result,
                Object != null
                && Object.HasStateAuthority);

            if (AEDv2Authority.TryGetApplied(matchId, out var v2Plan, out var v2Revision))
            {
                AEDv2PlanRevision = v2Revision;
                AEDv2PlanFingerprint = v2Plan.Fingerprint();
                AEDv2E2ELog.State(
                    "NETWORK_REVISION_PUBLISHED",
                    fields: $"revision={v2Revision} " +
                            $"fingerprint={v2Plan.Fingerprint()}");
            }

            if (decisionPoint == ScenarioDecisionPoint.PreMatch)
                RefreshAEDv2ReviveBonusesAuthoritative();

            authority?.NotifyScenarioResolutionFinalized(
                matchId,
                scenarioRuntime.LastResolutionRecord);
        }

        private void ApplyScenarioConfigAuthoritative(ScenarioConfig config, Guid matchId)
        {
            if (config == null
                || Object == null
                || !Object.HasStateAuthority)
            {
                return;
            }

            var nextRevision =
                ScenarioConfigRevision + 1;

            if (nextRevision == 0)
            {
                nextRevision = 1;
            }

            // Exact durable identity/provenance.
            AppliedScenarioConfigVersion =
                config.ScenarioConfigVersion;

            AppliedScenarioPolicyVersion =
                config.PolicyVersion;

            AppliedScenarioMapId =
                config.MapId;

            AppliedScenarioMonsterType =
                config.MonsterType;

            AppliedScenarioObjectiveSpawnSetId =
                config.ObjectiveSpawnSetId;

            AppliedScenarioRouteModifier =
                config.RouteModifier;

            AppliedScenarioFallbackConfigId =
                config.FallbackConfigId;

            ScenarioConfigSourceValue =
                config.ConfigSource == ScenarioConfigSource.Adaptive
                    ? 1
                    : 0;

            // Durable gameplay values.
            ScenarioSupportItemBudget =
                config.SupportItemBudget;

            ScenarioDetectionFillRate =
                config.MonsterParameters.DetectionFillRate;

            ScenarioDetectionDecayRate =
                config.MonsterParameters.DetectionDecayRate;

            ScenarioChaseSpeed =
                config.MonsterParameters.ChaseSpeed;

            ScenarioSearchDuration =
                config.MonsterParameters.SearchDuration;

            ScenarioEscapeDoorTimerSeconds =
                config.FinalHuntParameters.EscapeDoorTimerSeconds;

            HasAppliedScenarioConfig = true;

            // Commit marker MUST be last networked write.
            ScenarioConfigRevision =
                nextRevision;

            // Publish exact authoritative object only AFTER durable commit.
            ScenarioConfigAuthorityRuntime
                .EnsureExists()
                .Apply(
                    matchId,
                    config);
        }

        private bool TryBuildReplicatedScenarioConfig(
            out ScenarioConfig config)
        {
            config = null;

            if (ScenarioConfigSourceValue != 0
                && ScenarioConfigSourceValue != 1)
            {
                return false;
            }

            if (!HasAppliedScenarioConfig
                || ScenarioConfigRevision == 0)
            {
                return false;
            }

            var scenarioConfigVersion =
                AppliedScenarioConfigVersion.ToString();

            var policyVersion =
                AppliedScenarioPolicyVersion.ToString();

            var mapId =
                AppliedScenarioMapId.ToString();

            var monsterType =
                AppliedScenarioMonsterType.ToString();

            var objectiveSpawnSetId =
                AppliedScenarioObjectiveSpawnSetId.ToString();

            var routeModifier =
                AppliedScenarioRouteModifier.ToString();

            var fallbackConfigId =
                AppliedScenarioFallbackConfigId.ToString();

            if (string.IsNullOrWhiteSpace(scenarioConfigVersion)
                || string.IsNullOrWhiteSpace(policyVersion)
                || string.IsNullOrWhiteSpace(mapId)
                || string.IsNullOrWhiteSpace(monsterType)
                || string.IsNullOrWhiteSpace(objectiveSpawnSetId)
                || string.IsNullOrWhiteSpace(routeModifier)
                || string.IsNullOrWhiteSpace(fallbackConfigId))
            {
                return false;
            }

            if (ScenarioSupportItemBudget < 0
                || !double.IsFinite(ScenarioDetectionFillRate)
                || !double.IsFinite(ScenarioDetectionDecayRate)
                || !double.IsFinite(ScenarioChaseSpeed)
                || !double.IsFinite(ScenarioSearchDuration)
                || !double.IsFinite(ScenarioEscapeDoorTimerSeconds))
            {
                return false;
            }

            if (ScenarioConfigSourceValue != 0
                && ScenarioConfigSourceValue != 1)
            {
                return false;
            }

            var source =
                ScenarioConfigSourceValue == 1
                    ? ScenarioConfigSource.Adaptive
                    : ScenarioConfigSource.Fixed;

            config =
                new ScenarioConfig(
                    scenarioConfigVersion,
                    policyVersion,
                    source,
                    mapId,
                    monsterType,
                    objectiveSpawnSetId,
                    ScenarioSupportItemBudget,
                    new ScenarioMonsterParameters(
                        ScenarioDetectionFillRate,
                        ScenarioDetectionDecayRate,
                        ScenarioChaseSpeed,
                        ScenarioSearchDuration),
                    routeModifier,
                    new ScenarioFinalHuntParameters(
                        ScenarioEscapeDoorTimerSeconds),
                    fallbackConfigId);

            return true;
        }

        private void TryLogFusionScenarioConfig()
        {
            if (Object == null ||
                !Object.IsValid ||
                !HasAppliedScenarioConfig ||
                ScenarioConfigRevision == 0 ||
                _lastLoggedFusionScenarioConfigRevision ==
                    ScenarioConfigRevision)
            {
                return;
            }

            if (!TryBuildReplicatedScenarioConfig(out var config) ||
                config == null)
            {
                return;
            }

            var role = Object.HasStateAuthority
                ? "Host"
                : "Client";

            var matchId = "unknown";
            var authority = MatchAuthorityRuntime.Instance;

            if (authority != null &&
                authority.TryGetMatchId(out var resolvedMatchId))
            {
                matchId = resolvedMatchId.ToString("D");
            }

            Debug.Log(
                $"[AED_P8][FUSION_CONFIG] " +
                $"role={role} " +
                $"match={matchId} " +
                $"object={Object.Id} " +
                $"source={ScenarioConfigSourceValue} " +
                $"budget={ScenarioSupportItemBudget} " +
                $"version={config.ScenarioConfigVersion} " +
                $"revision={ScenarioConfigRevision} " +
                $"unityFingerprint={ScenarioConfigFingerprint.Compute(config)}");

            _lastLoggedFusionScenarioConfigRevision =
                ScenarioConfigRevision;
        }

        private bool TryPublishReplicatedScenarioConfigToRegistry()
        {
            if (!HasAppliedScenarioConfig
                || ScenarioConfigRevision == 0)
            {
                return false;
            }

            var authority =
                MatchAuthorityRuntime.Instance;

            if (authority == null
                || !authority.TryGetMatchId(
                    out var matchId)
                || matchId == Guid.Empty)
            {
                return false;
            }

            if (_lastPublishedScenarioConfigMatchId
                    == matchId
                && _lastPublishedScenarioConfigRevision
                    == ScenarioConfigRevision)
            {
                return true;
            }

            if (!TryBuildReplicatedScenarioConfig(
                    out var config)
                || config == null)
            {
                return false;
            }

            ScenarioConfigRuntimeRegistry.Apply(
                matchId,
                config);

            _lastPublishedScenarioConfigMatchId =
                matchId;

            _lastPublishedScenarioConfigRevision =
                ScenarioConfigRevision;

            return true;
        }
    }
}
