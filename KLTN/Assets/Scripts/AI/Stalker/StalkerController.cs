using System;
using System.Collections.Generic;
using EchoProtocol.AI.Common;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.AI.Common.Spatial;
using EchoProtocol.AI.Listener.Noise;
using EchoProtocol.AI.Listener.Perception;
using EchoProtocol.AI.Stalker.Hearing;
using EchoProtocol.AI.Stalker.Spatial;
using EchoProtocol.AI.Stalker.Spatial.Strategic;
using EchoProtocol.AI.Stalker.Telemetry;
using EchoProtocol.Diagnostics;
using EchoProtocol.Gameplay;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Authority;
using EchoProtocol.Player;
using Fusion;
using UnityEngine;
using UnityEngine.AI;

namespace EchoProtocol.AI.Stalker
{
    public enum StalkerAttackResult
    {
        None,
        Hit,
        Miss
    }

    internal enum RoomSweepCurrentRoomResult
    {
        NotApplicable,
        DestinationSet,
        RoomCleared,
        Exhausted,
        Failed
    }

    [RequireComponent(typeof(NavMeshAgent))]
    public sealed class StalkerController : MonoBehaviour
    {
        [SerializeField] private StalkerVisionSensor visionSensor;


        [Header("Smart Patrol Director")]
        [SerializeField] private bool useSmartPatrolDirector = true;
        [SerializeField]
        private StalkerSmartPatrolSettings smartPatrolSettings =
            new StalkerSmartPatrolSettings();

        [Header("Scenario Overrides")]

        [SerializeField]
        [Tooltip("When enabled, AED/Scenario monster parameters override Detection, Detection Decay, Chase Speed, and Search Duration. Disable this to tune those values directly from the StalkerNetwork prefab.")]
        private bool useScenarioMonsterOverrides = false;

        [Header("Movement Speed")]
        [SerializeField, Min(0f)] private float patrolSpeed = 6f;
        [SerializeField, Min(0f)] private float chaseSpeed = 7f;
        private bool _hasRemoteFixedSpeeds;
        private float _remoteFixedPatrolSpeed;
        private float _remoteFixedChaseSpeed;
        private float? _automaticAdaptiveChaseSpeed;

        private float? _automaticAdaptiveDetectionSeconds;
        private float? _automaticAdaptiveSearchSeconds;

        public void SetAutomaticAdaptiveTuning(float? chase, float? detection, float? search)
        {
            _automaticAdaptiveChaseSpeed = chase;
            _automaticAdaptiveDetectionSeconds = detection;
            _automaticAdaptiveSearchSeconds = search;
        }

        public void ApplyRemoteFixedBalance(RemoteFixedBalanceSnapshot snapshot)
        {
            _hasRemoteFixedSpeeds = snapshot != null;
            if (_hasRemoteFixedSpeeds)
            {
                _remoteFixedPatrolSpeed = snapshot.stalker.patrolSpeed;
                _remoteFixedChaseSpeed = snapshot.stalker.chaseSpeed;
                Debug.Log(
                    $"[RemoteFixed] Stalker applied: patrol={_remoteFixedPatrolSpeed}, " +
                    $"chase={_remoteFixedChaseSpeed}");
            }

            ApplyMovementSpeedForCurrentState();
        }

        [Header("Diagnostics")]
        [SerializeField] private bool enableDiagnostics;

        [Header("Spatial Planning")]
        [SerializeField] private int candidateBfsDepth = 3;

        [Header("Detection")]

        [SerializeField, Min(0.05f)]
        [Tooltip("Seconds the player must remain continuously visible before DETECT promotes to CHASE.")]
        private float detectionDurationSeconds = 2f;

        [SerializeField, Min(0.05f)]
        [Tooltip("Seconds for a full detection meter to decay back to zero after losing sight of the player.")]
        private float detectionDecayDurationSeconds = 1f;

        [SerializeField, Min(0f)]
        private float detectTurnSpeedDegrees = 360f;

        // Legacy/internal meter values.
        // Kept for AED, scenario configuration, diagnostics, and existing tests.
        [SerializeField, HideInInspector]
        private float detectionMeterFull = 1f;

        [SerializeField, HideInInspector]
        private float detectionFillRate = 0.5f;

        [SerializeField, HideInInspector]
        private float detectionDecayRate = 1f;

        [Header("Search Spike Defaults")]
        [SerializeField]
        [Tooltip("Active SEARCH time budget; LKP sniff and search point holds pause this timer.")]
        private float searchDuration = 3f;
        [SerializeField] private float searchRadius = 8f;

        [Header("Vehicle Noise Investigation")]
        [SerializeField, Min(1f)]
        private float vehicleInvestigationSeconds = 60f;

        [SerializeField, Min(1f)]
        private float vehicleReinvestigationCooldownSeconds = 180f;

        [SerializeField, Min(0.5f)]
        private float vehicleInvestigationArrivalDistance = 3f;

        [Header("Search Reacquire Detect")]
        [SerializeField, Min(0f)]
        private float searchReacquireDetectHoldSeconds = 1f;

        [Header("Search LKP Presentation")]
        [SerializeField, Min(0.1f)]
        private float searchLkpSniffDurationSeconds = 3f;

        [Header("Search Point Hold")]
        [SerializeField, Min(0.1f)]
        private float searchPointHoldDurationSeconds = 3f;

        [Header("Hide Spot Inspection")]
        [SerializeField, Min(0f)] private float hideSpotSearchRadius = 6f;
        [SerializeField, Min(0f)] private float hideSpotInspectDistance = 1.5f;
        [SerializeField, Min(0f)] private float hideSpotInspectDuration = 0.75f;
        [SerializeField, Min(0f)] private float hideSpotReinspectCooldown = 8f;
        [SerializeField, Min(0f)] private float hideSpotConfirmedUseBias = 2f;
        [SerializeField, Min(0f)] private float hideSpotEmptyInspectionPenalty = 1.5f;

        [Header("Chase Navigation Defaults")]
        [SerializeField] private float chaseDestinationRefreshDistance = 0.5f;
        [SerializeField] private float chaseDestinationRefreshInterval = 0.5f;
        [SerializeField, Min(0f)] private float chasePredictionLeadSeconds = 0.2f;
        [SerializeField, Min(0f)] private float chasePredictionMaxDistance = 1.5f;
        [SerializeField, Min(0f)] private float chaseVisualLossGraceSeconds = 2f;

        [Header("Chase Retarget")]
        [SerializeField, Min(0f)]
        private float chaseRetargetDistanceAdvantage = 1f;

        [SerializeField, Min(0f)]
        private float chaseRetargetCooldownSeconds = 0.5f;

        [Header("Chase Runtime Diagnostics")]
        [SerializeField] private bool chaseRuntimeDiagnostics;
        [SerializeField, Min(0.02f)]
        private float chaseRuntimeDiagnosticInterval = 0.10f;

        private const float AttackCommitWindowSeconds = 0.25f;

        [Header("Attack Spike Defaults")]
        [SerializeField] private float attackRange = 2.8f;
        [SerializeField] private float attackWindup = 0.75f;
        [SerializeField] private float attackRecovery = 1f;
        [SerializeField]
        [Tooltip("Damage for the legacy PlayerDownState path; the typed attack uses its consequence sink.")]
        private float attackDamage = 100f;

        [Header("Hide Spot Reveal")]
        [SerializeField, Min(0f)]
        private float hideSpotRevealGraceSeconds = 1.5f;

        [SerializeField, Min(0f)]
        private float hideSpotRevealTrackSeconds = 0.35f;

        [Header("Player Pressure Fairness")]

        [SerializeField, Range(0.1f, 1f)]
        private float playerPressureStopThreshold =
            0.85f;

        [SerializeField, Min(1f)]
        private float playerPressureDecayWindowSeconds =
            120f;

        [SerializeField, Range(0f, 1f)]
        private float playerPressureAcquireGain =
            0.15f;

        [SerializeField, Range(0f, 1f)]
        private float playerPressureHideRevealGain =
            0.45f;

        [Header("World Interaction")]
        [SerializeField, Min(0.1f)] private float worldInteractionDistance = 1.15f;
        [SerializeField, Min(0.01f)] private float stalkerDoorBreakDurationSeconds = 3f;
        [SerializeField, Min(0.01f)] private float worldInteractionProbeRadius = 0.35f;
        [SerializeField, Min(0f)] private float worldInteractionTurnSpeedDegrees = 720f;

        [Header("Debug Runtime")]
        [SerializeField] private StalkerState currentState = StalkerState.PATROL;
        [SerializeField] private float detectionMeter;

        private float _detectMinimumHoldRemaining;
        private bool _detectWasDecaying;
        private bool _detectRotationOwnershipCaptured;
        private bool _detectPreviousAgentUpdateRotation;

        [SerializeField] private Transform detectionTarget;
        [SerializeField] private Transform currentTarget;
        [SerializeField] private Vector3 lastKnownPosition;
        [SerializeField] private float searchElapsedTime;
        [SerializeField] private float attackElapsedTime;
        [SerializeField] private StalkerAttackResult lastAttackResult;
        [SerializeField] private float recoverElapsedTime;

        [Header("Spatial Diagnostics")]
        [SerializeField] private RegionGraphFallbackReason regionGraphFallbackReason;
        [SerializeField] private int searchCandidateNodeId = -1;

        private const float TargetSelectionTieEpsilon = 0f;
        private const float TopologyPathSegmentSampleSpacing = 1f;
        private const int MaxTopologyPathSegmentSamples = 8;
        private const float EmergencyNavMeshRecoverySampleDistance = 2f;

        private readonly StalkerTargetHistoryMemory
            _targetHistoryMemory =
                new StalkerTargetHistoryMemory();

        private readonly List<StalkerTargetPolicyCandidate>
            _targetPolicyCandidates =
                new List<StalkerTargetPolicyCandidate>(4);

        private readonly Dictionary<PlayerId, double>
            _detectDecayUntilByPlayer =
                new Dictionary<PlayerId, double>();

        private readonly List<StalkerTargetPolicyCandidate>
            _searchTargetPolicyCandidates =
                new List<StalkerTargetPolicyCandidate>(4);

        private readonly StalkerMemory _memory =
            new StalkerMemory();

        private readonly StalkerHearingMemory _hearingMemory =
            new StalkerHearingMemory();

        private readonly StalkerHearingSelector _hearingSelector =
            new StalkerHearingSelector();

        private readonly StalkerHideSpotMemory _hideSpotMemory =
            new StalkerHideSpotMemory();

        private readonly StalkerHideSpotSelector _hideSpotSelector =
            new StalkerHideSpotSelector();

        private readonly StalkerUnityHideSpotAdapter _hideSpotAdapter =
            new StalkerUnityHideSpotAdapter();

        private readonly List<StalkerHideSpotCandidate> _hideSpotCandidates =
            new List<StalkerHideSpotCandidate>();

        private readonly StalkerAttackController _attackController =
            new StalkerAttackController();

        private readonly StalkerBlackboard _blackboard =
            new StalkerBlackboard();
        private StalkerNavigationController _navigation;
        private NavMeshSpatialGraph _spatialPatrolGraph;
        [SerializeField] private RegionGraphAsset regionGraphAsset;
        private CoverageMemory _coverageMemory;
        private RegionGraph _regionGraph;
        private RegionSemanticZone _patrolZone = RegionSemanticZone.Unknown;
        private LocalPatrolSelector _localPatrolSelector;
        private RoomSweepCoverageMemory _roomSweepCoverageMemory;
        private RoomSweepPlanner _roomSweepPlanner;
        private RoomSweepGlobalPlanner _roomSweepGlobalPlanner;
        private StalkerStrategicPatrolRuntime _strategicPatrolRuntime;
        private double _nextCrowdedPatrolRefreshSeconds;
        private RegionId _crowdedPatrolTargetRegion = RegionId.Invalid;
        private bool _hasPatrolVariationSeed;
        private int _patrolVariationSeed;
        private int _patrolNearOptimalHopSlack;
        private StalkerSearchPlanner _searchPlanner;
        private StalkerSearchContext _searchContext;

        private bool _searchLkpSniffActive;
        private float _searchLkpSniffElapsed;
        private bool _searchLkpSniffCompletedForCurrentSearch;
        private int _searchLkpSniffOrdinal;

        private bool _searchPointHoldActive;
        private float _searchPointHoldElapsed;

        private StalkerNavigationObjectiveKind
            _searchPointHoldObjectiveKind =
                StalkerNavigationObjectiveKind.None;

        private int _searchPointHoldCandidateNodeId = -1;
        private bool _specialEncounterOverrideActive;
        private StalkerHidingInvestigation _hidingInvestigation;
        private readonly StalkerWorldInteractionDriver _worldInteractionDriver = new StalkerWorldInteractionDriver();
        private int _roomSweepFallbackNodeId = -1;
        private readonly Dictionary<Vector2Int, int> _floodedPatrolVisits = new();
        private int _floodedPatrolVisitSequence;

        private static Vector2Int FloodedPatrolSector(Vector3 position) =>
            new Vector2Int(Mathf.FloorToInt(position.x / 20f), Mathf.FloorToInt(position.z / 20f));

        private int FloodedPatrolLastVisit(Vector3 position) =>
            _floodedPatrolVisits.TryGetValue(FloodedPatrolSector(position), out var visit) ? visit : 0;

        private float _nextRoomSweepFallbackAttemptSeconds;
        private const int RoomSweepPathChecksPerTick = 4;
        private double _roomSweepPathBudgetSeconds = double.NegativeInfinity;
        private int _roomSweepPathChecksRemaining;
        private bool _roomSweepPlanningDeferred;
        private List<SpatialNode> _roomSweepFallbackCandidates;
        private int _roomSweepFallbackCandidateIndex;
        private int _roomSweepVisualCoverageCursor;
        private readonly HashSet<int> _rejectedRoomSweepFallbackNodeIds = new HashSet<int>();
        private RegionId _currentRegionId = RegionId.Invalid;
        private RegionId _previousRegionId = RegionId.Invalid;
        private long _searchEpisodeSequence;
        private bool _hasLastChaseRequestedDestination;
        private Vector3 _lastChaseRequestedDestination;
        private float _chaseDestinationRefreshElapsed;
        private float _chaseVisualLossElapsed;
        private double _nextChaseRuntimeDiagnosticTime;
        private bool _hasChaseDiagnosticVisibilityState;
        private bool _lastChaseDiagnosticVisible;
        private bool _hasPreviousChaseObservation;
        private Vector3 _previousChaseObservedPosition;
        private float _previousChaseObservationTimeSeconds;
        private double _lastChaseRetargetTimeSeconds = double.NegativeInfinity;
        private bool _hideSpotRevealGraceActive;
        private bool _v02HideRevealCaptured;
        private float _v02HideRevealTrack;
        private float _v02HideRevealGrace;
        private float _hideSpotRevealGraceElapsed;
        private PlayerId _hideSpotRevealPlayerId = PlayerId.Invalid;
        private bool _hideSpotInspectionLogged;
        private bool _navigationRecoveryAttemptUsed;
        private StalkerNavigationObjectiveKey _navigationObjectiveKey;
        private readonly HashSet<int> _rejectedRoomSweepTransitNodeIds = new HashSet<int>();
        private readonly HashSet<RegionId> _rejectedRoomSweepGlobalRegionIds = new HashSet<RegionId>();
        private const int MaxRoomSweepProbeFailuresPerAnchor = 4;
        private int _roomSweepProbeFailureAnchorNodeId = -1;
        private RegionId _roomSweepProbeFailureAnchorRegionId = RegionId.Invalid;
        private int _roomSweepProbeFailureCountForAnchor;
        private bool _searchCandidatePlanningExhausted;
        private bool _isSimulating;
        private float _currentSimulationDeltaSeconds;
        private double _currentSimulationSeconds;
        private AiSimulationStep _currentSimulationStep;
        private StalkerAttackTargetSnapshot? _currentAttackTargetSnapshot;
        private StalkerSearchEndedFact _lastCommittedSearchEndedFact;
        private SearchEpisodeId _lastCommittedSearchEpisodeId;
        private long _legacySimulationTick;
        private ScenarioMonsterParameters _scenarioMonsterParameters;
        private bool _hasScenarioMonsterParameters;
        private bool _managedFixedMonsterParameters;
        private bool _aedv2ProfileOwnsTuning;
        private IReadOnlyList<StalkerTargetCandidate> _currentVisibleTargetCandidates;
        private IReadOnlyList<PlayerId> _currentVisibleObjectiveCarrierIds;
        private IReadOnlyList<StalkerTargetStatus> _currentTargetStatuses;
        private IReadOnlyList<HearingObservation>
            _currentHearingObservations;
        private bool _vehicleInvestigationLocked;
        private double _vehicleNoiseIgnoreUntilSeconds;
        private RuntimeNoiseType _activeHeardNoiseType;
        private bool _hasActiveHeardNoiseType;
        private readonly List<HearingObservation>
            _filteredHearingObservations =
                new List<HearingObservation>();
        private IReadOnlyList<StalkerFlashlightObservation> _currentFlashlightObservations;
        private System.DateTime
            _currentHearingEvaluationTimeUtc;
        private bool _roomSweepSuppressLegacyGateLogged;
        private bool _roomSweepNavigationGateUsableLogged;
        private bool _roomSweepNavigationGateBlockedLogged;
        private bool _roomSweepSelfProbeScanActive;
        private int _roomSweepSelfProbeScanNodeId = -1;
        private RegionId _roomSweepSelfProbeScanRegionId = RegionId.Invalid;
        private float _roomSweepSelfProbeScanAccumulatedDegrees;
        private bool _roomSweepSelfProbeScanHasAgentRotationOwnership;
        private bool _roomSweepSelfProbeScanPreviousAgentUpdateRotation;
        private readonly HashSet<int> _roomSweepResidualDiagLoggedRegionIds = new HashSet<int>();

        public StalkerState CurrentState => currentState;
        public bool SpecialEncounterOverrideActive => _specialEncounterOverrideActive;
        public bool IsSearchLkpSniffActive => _searchLkpSniffActive;
        public bool IsSearchPointHoldActive => _searchPointHoldActive;
        public float SearchLkpSniffProgress01 => !_searchLkpSniffActive
            ? 0f
            : Mathf.Clamp01(
                _searchLkpSniffElapsed / Mathf.Max(
                    0.1f,
                    searchLkpSniffDurationSeconds));
        public float SearchPointHoldProgress01 => !_searchPointHoldActive
            ? 0f
            : Mathf.Clamp01(
                _searchPointHoldElapsed / Mathf.Max(
                    0.1f,
                    searchPointHoldDurationSeconds));
        public int SearchLkpSniffOrdinal => _searchLkpSniffOrdinal;
        public float DetectionMeter => detectionMeter;
        public Transform DetectionTarget => detectionTarget;
        public Transform CurrentTarget => currentTarget;
        public bool HasActiveHideSpotInvestigation => _hidingInvestigation?.HasActiveCandidate == true;
        public Vector3 LastKnownPosition => lastKnownPosition;
        public float SearchElapsedTime => searchElapsedTime;
        public float AttackElapsedTime => attackElapsedTime;
        public StalkerAttackResult LastAttackResult => lastAttackResult;
        public float RecoverElapsedTime => recoverElapsedTime;
        public StalkerBlackboard Blackboard => _blackboard;
        public RegionGraphFallbackReason RegionGraphFallbackReason => regionGraphFallbackReason;
        public SearchEpisodeId ActiveSearchEpisodeId => _searchContext?.EpisodeId ?? SearchEpisodeId.Invalid;
        public PlayerId DetectionTargetId => _memory.DetectionTargetId;
        public PlayerId CurrentTargetId => _memory.CurrentTargetId;
        public StalkerAttackEpisodeId ActiveAttackEpisodeId => _attackController.ActiveEpisodeId;
        public PlayerId AttackTargetId => _attackController.AttackTargetId;
        public bool HitMomentResolved => _attackController.HitMomentResolved;
        public StalkerAttackOutcome AttackOutcome => _attackController.Outcome;
        public StalkerAttackResolutionResult AttackResolutionResult => _attackController.LastResolutionResult;
        public int AttackResolutionCount => _attackController.ResolutionCount;
        public StalkerAttackEpisode ActiveAttackEpisode => _attackController.ActiveEpisode;
        public float AttackWindupSeconds => GetAttackWindup();
        public float AttackRecoverySeconds => GetAttackRecovery();
        public bool HasCommittedAttackResolutionFact => _attackController.HasCommittedResolutionFact;
        public StalkerAttackResolvedFact LastCommittedAttackResolutionFact => _attackController.LastCommittedResolutionFact;
        public bool HasCommittedSearchEndedFact => _lastCommittedSearchEndedFact.IsValid;
        public StalkerSearchEndedFact LastCommittedSearchEndedFact => _lastCommittedSearchEndedFact;
        public StalkerSearchContext ActiveSearchContext => _searchContext;
        public bool HasLastKnownPosition => _memory.HasLastKnownPosition;
        public bool HasLastSeenDirection => _memory.HasLastSeenDirection;
        public Vector3 LastSeenDirection => _memory.LastSeenDirection;
        public bool HasTargetLastSeenTime => _memory.HasTargetLastSeenTime;
        public AiSimulationTime TargetLastSeenTime => _memory.TargetLastSeenTime;
        public int SearchCandidateNodeId => searchCandidateNodeId;
        public NavigationFailureReason NavigationFailureReason => _navigation?.CurrentFailureReason ?? EchoProtocol.AI.Stalker.NavigationFailureReason.AgentUnavailable;
        public NavigationPathStatus NavigationPathStatus => _navigation?.GetPathStatus() ?? NavigationPathStatus.AgentUnavailable;
        public NavigationExecutionStatus NavigationExecutionStatus => _navigation?.GetExecutionStatus() ?? NavigationExecutionStatus.Failed;
        public StalkerWorldInteractionKind CurrentWorldInteractionKind => _worldInteractionDriver.CurrentKind;
        public float WorldInteractionProgress01 => _worldInteractionDriver.InteractionProgress01;
        public Component CurrentWorldInteractionBlocker => _worldInteractionDriver.CurrentBlocker;
        public bool TryReadV02NoiseDiversion(out string noiseId, out Vector3 destination)
        {
            noiseId = string.Empty; destination = default;
            if (currentState != StalkerState.SEARCH || !_hasActiveHeardNoiseType || _activeHeardNoiseType != RuntimeNoiseType.NOISE_MAKER ||
                !_hearingMemory.HasActiveNoiseInvestigation || _searchContext == null || _searchContext.Source != StalkerSearchSource.HeardNoise ||
                _navigation == null || !_navigation.TryGetActiveDestination(out destination) ||
                Vector3.Distance(destination, _hearingMemory.InvestigationPosition) > AEDV02PilotOpportunities.NoiseProjectionRadius) return false;
            noiseId = _hearingMemory.ActiveNoiseEventId;
            return !string.IsNullOrWhiteSpace(noiseId);
        }
        public IPlayerAttackConsequenceSink AttackConsequenceSink { get; set; }
        public bool SuppressLegacyUpdateSimulation { get; set; }
        public IReadOnlyDictionary<PlayerId, int> V02TargetTiers { get; set; }
        public float AppliedHideRevealTrackSeconds => _v02HideRevealCaptured ? _v02HideRevealTrack : hideSpotRevealTrackSeconds;
        public float AppliedHideRevealGraceSeconds => _v02HideRevealCaptured ? _v02HideRevealGrace : hideSpotRevealGraceSeconds;
        public StalkerHideSpotInspectionConfig V02CabinetInspectionConfig => GetHideSpotInspectionConfig();
        private readonly Dictionary<ulong, PlayerId> _v02KnownHidePlayers = new Dictionary<ulong, PlayerId>();
        public double V02ProactiveSeekPausedUntil { get; set; }
        public void ResetV02PlayerFairness() { V02TargetTiers = null; _v02KnownHidePlayers.Clear(); V02ProactiveSeekPausedUntil = 0; }
        public void RecordV02SeenHideEntry(ulong spot, PlayerId player)
        {
            if (spot != 0 && player.IsValid) _v02KnownHidePlayers[spot] = player;
        }
        private int V02KnownHideTier(ulong spot) => _v02KnownHidePlayers.TryGetValue(spot, out var player) &&
            V02TargetTiers != null && V02TargetTiers.TryGetValue(player, out var tier) ? tier : -1;
        public bool HasScenarioMonsterParameters => _hasScenarioMonsterParameters;
        public bool UsesScenarioMonsterOverrides =>
            ShouldUseScenarioMonsterParameters();
        public double AppliedDetectionFillRate => GetDetectionFillRate();
        public double AppliedDetectionDecayRate => GetDetectionDecayRate();
        public double AppliedChaseSpeed => GetChaseSpeed();
        public double AppliedSearchDuration => GetSearchDuration();
        public float AppliedDetectionAcquireSeconds =>
            _automaticAdaptiveDetectionSeconds ?? RemoteFixedBalanceSnapshot.GameplayValue("stalkerDetectSeconds", detectionDurationSeconds);
        public float AppliedPostChaseCooldownSeconds => smartPatrolSettings?.PostChaseCooldownSeconds ?? 18f;
        public bool SmartPatrolEnabled => useSmartPatrolDirector;
        public float SmartPatrolOccupancySampleIntervalSeconds =>
            smartPatrolSettings != null
                ? smartPatrolSettings.OccupancySampleIntervalSeconds
                : 0.5f;

        public bool CanStartSpecialEncounter(float maxDirectorPressure01) =>
            !useSmartPatrolDirector
            || _strategicPatrolRuntime == null
            || _strategicPatrolRuntime.CanStartMajorEncounter(
                maxDirectorPressure01);

        public void RecordSpecialEncounterCompleted(
            double nowSeconds,
            float directorCooldownSeconds)
        {
            if (!useSmartPatrolDirector)
            {
                return;
            }

            _strategicPatrolRuntime?.RecordMajorEncounter(
                nowSeconds,
                directorCooldownSeconds);

        }

        public float GetRecentTargetPressure01(
            PlayerId playerId,
            AiSimulationTime now,
            float decayWindowSeconds)
        {
            if (!playerId.IsValid
                || !now.IsValid
                || decayWindowSeconds <= 0f)
            {
                return 0f;
            }

            return _targetHistoryMemory.GetTargetHistory01(
                playerId,
                now,
                decayWindowSeconds);
        }

        public void ConfigureSalvageGraph(RegionGraphAsset asset)
        {
            if(!EchoProtocol.Salvage.SalvageSite.IsActive)return;
            regionGraphAsset=asset;ConfigurePatrolZone(RegionSemanticZone.Zone01);
        }
        public bool InvestigateSalvageNoise(Vector3 position)
        {
            if (!EchoProtocol.Salvage.SalvageSite.IsActive
                || currentState is StalkerState.DETECT or StalkerState.CHASE or StalkerState.ATTACK or StalkerState.RECOVER
                || _worldInteractionDriver.HasActiveInteraction
                || EchoProtocol.Salvage.SalvageRunState.EnemySafe(position)) return false;
            ClearDetectionContext();ClearTargetContext();currentState=StalkerState.SEARCH;
            RestartHeardNoiseSearchAt(position);return true;
        }

        public bool InvestigatePurgeRitual(Vector3 position)
        {
            if(!_purgeControlled || !_purgeHunting || currentState==StalkerState.CHASE || currentState==StalkerState.ATTACK)return false;
            // This is knowledge of a completed ritual, never the hidden position of a player.
            ClearDetectionContext();ClearTargetContext();
            currentState=StalkerState.SEARCH;
            RestartHeardNoiseSearchAt(position);
            return true;
        }

        internal void LeaveSalvageBaseEntrance(EchoProtocol.Salvage.SalvageSite site)
        {
            _attackController.ClearActiveEpisode();
            ClearTargetContext();
            ClearSearchRuntimeContext();
            StopAgentPath();
            currentState = StalkerState.PATROL;
            if (site.RandomMap != null && CanUseNavigation())
            {
                foreach (var sample in site.RandomMap.NavigationSamples)
                {
                    if (sample == null || site.IsNearBaseForEnemyPatrol(sample.position)
                        || !_navigation.EvaluateDestination(sample.position).IsComplete) continue;
                    currentState = StalkerState.SEARCH;
                    RestartHeardNoiseSearchAt(sample.position);
                    return;
                }
            }
            SetCurrentPatrolDestination();
        }
        public bool CanAcceptPurgeAreaSearch => _purgeControlled && _purgeHunting
            && !SpecialEncounterOverrideActive && !HasActiveHideSpotInvestigation
            && (currentState == StalkerState.PATROL || currentState == StalkerState.SEARCH);

        private bool UseFloodedPurgePatrol => _purgeControlled && AlienHuntMission.Instance != null
            && AlienHuntMission.Instance.gameObject.scene.name == AlienHuntMission.SceneName;

        public bool CanAcceptPurgeRingPatrol => UseFloodedPurgePatrol
            && !SpecialEncounterOverrideActive && !HasActiveHideSpotInvestigation
            && (currentState == StalkerState.PATROL || currentState == StalkerState.SEARCH);

        public bool TryBeginPurgeRingPatrol(Vector3 destination)
        {
            if (!CanAcceptPurgeRingPatrol || !CanUseNavigation()
                || !_navigation.EvaluateDestination(destination).IsComplete) return false;
            ClearDetectionContext();
            ClearTargetContext();
            ClearSearchRuntimeContext();
            currentState = StalkerState.SEARCH;
            searchElapsedTime = 0f;
            Vector3 direction = destination - transform.position;
            EnsureSearchContext(StalkerSearchSource.HeardNoise, destination,
                direction.sqrMagnitude > .001f ? direction.normalized : transform.forward);
            return TrySetSearchOriginDestination(destination);
        }

        public bool TryBeginPurgeAreaSearch(Vector3 destination)
        {
            if (!CanAcceptPurgeAreaSearch || !CanReachPurgeTarget(destination)) return false;
            ClearDetectionContext();
            ClearTargetContext();
            currentState = StalkerState.SEARCH;
            RestartHeardNoiseSearchAt(destination);
            return true;
        }

        private PlayerId _purgeAssignedTarget = PlayerId.Invalid;
        private Vector3 _purgeAssignedPosition;

        public bool CanReachPurgeTarget(Vector3 position) =>
            UseFloodedPurgePatrol && CanUseNavigation() && TryResolveReachableChaseDestination(position, out _);

        public void ReleaseBlockedPurgeTarget()
        {
            if (!UseFloodedPurgePatrol || currentState != StalkerState.CHASE) return;
            _purgeAssignedTarget = PlayerId.Invalid;
            EndSpecialEncounterOverrideToPatrol();
        }

        public void SetPurgeHuntTarget(PlayerId target, Vector3 position)
        {
            _purgeAssignedTarget = target;
            _purgeAssignedPosition = position;
            if (!UseFloodedPurgePatrol || !CanAcceptPurgeAreaSearch || !target.IsValid) return;
            ClearDetectionContext();
            ClearTargetContext();
            ClearSearchRuntimeContext();
            _memory.SetCurrentTarget(target);
            lastKnownPosition = position;
            currentState = StalkerState.CHASE;
            StopAgentPath();
            ResetChaseDestinationTracking();
            ApplyMovementSpeedForCurrentState();
        }

        private bool _purgeControlled, _purgeHunting;
        private bool PurgeUvContactActive => _purgeControlled && AlienHuntMission.Instance != null
            && NetworkMatchState.Instance != null && NetworkMatchState.Instance.PurgeUvContact;
        private int PurgeTier => _purgeControlled && AlienHuntMission.Instance != null && NetworkMatchState.Instance != null ? NetworkMatchState.Instance.PurgeRageTier : -1;
        private float PurgeDetectSeconds => PurgeTier switch { 0 => 2.5f, 1 => 2f, 2 => 1.5f, 3 => .6f, _ => 2f };
        private float _purgeChaseSpeed, _purgePatrolSpeed;
        public void ApplyPurgePolicy(bool hunting, bool frozen, float speed, float patrol = 3.2f)
        {
            bool changed = _purgeControlled && _purgeHunting != hunting;
            if (!hunting || frozen) _purgeAssignedTarget = PlayerId.Invalid;
            _purgeControlled = true; _purgeHunting = hunting; _purgeChaseSpeed = speed; _purgePatrolSpeed = patrol;
            if (!frozen && PurgeUvContactActive && currentState == StalkerState.ATTACK)
            {
                _attackController.ClearActiveEpisode();
                attackElapsedTime = 0f;
                lastAttackResult = StalkerAttackResult.Miss;
                currentState = StalkerState.CHASE;
                ApplyMovementSpeedForCurrentState();
            }
            if(frozen) BeginSpecialEncounterOverride();
            else if(_specialEncounterOverrideActive || changed
                || (!hunting && (currentState == StalkerState.DETECT
                    || currentState == StalkerState.CHASE
                    || currentState == StalkerState.ATTACK
                    || currentState == StalkerState.RECOVER))) EndSpecialEncounterOverrideToPatrol();
        }
        public void BeginSpecialEncounterOverride()
        {
            if (_specialEncounterOverrideActive)
            {
                return;
            }

            _specialEncounterOverrideActive = true;
            EndDetectRotationControl();
            ResetSearchLkpSniffRuntime();
            StopAgentPath();
        }

        public void EndSpecialEncounterOverrideToPatrol()
        {
            //
            // Release the Special Encounter ownership first.
            //
            _specialEncounterOverrideActive =
                false;

            //
            // The pre-special combat target must never survive the
            // JumpOut / hidden transfer / JumpIn sequence.
            //
            // After ReactionLock the normal FSM must reacquire only
            // from the CURRENT perception frame through PATROL ->
            // DETECT. It must never resume CHASE from stale memory.
            //
            _attackController.ClearActiveEpisode();

            ClearDetectionContext();
            ClearTargetContext();
            ClearSearchRuntimeContext();

            detectionTarget = null;
            currentTarget = null;

            detectionMeter = 0f;
            attackElapsedTime = 0f;
            recoverElapsedTime = 0f;

            ResetChaseDestinationTracking();
            ResetNavigationRecoveryBudget();

            StopAgentPath();

            currentState =
                StalkerState.PATROL;

            ApplyMovementSpeedForCurrentState();

            //
            // Do NOT set a patrol destination here.
            //
            // StalkerFusionRuntime calls controller.Simulate()
            // immediately after Special Encounter Tick.
            //
            // PATROL will therefore inspect the fresh authoritative
            // vision frame in that same simulation step:
            //
            // visible player -> DETECT
            // no visible player -> normal patrol
            //
            // This preserves the 1.5 s reaction opportunity and
            // prevents magical post-jump CHASE.
            //
        }

        public bool TrySetSpecialEncounterDestination(
            Vector3 destination)
        {
            if (!_specialEncounterOverrideActive)
            {
                return false;
            }

            InitializeNavigation();
            if (!CanUseNavigation())
            {
                return false;
            }

            var evaluation = _navigation.EvaluateDestination(destination);
            if (!evaluation.IsComplete)
            {
                return false;
            }

            var result = _navigation.RequestDestination(
                destination,
                NavigationRequestIntent.NewGoal);
            return result.IsAccepted;
        }

        public bool HasArrivedAtSpecialEncounterDestination(
            float tolerance)
        {
            if (!_specialEncounterOverrideActive
                || _navigation == null
                || !_navigation.HasActiveDestination)
            {
                return false;
            }

            if (_navigation.HasArrived())
            {
                return true;
            }

            if (!_navigation.TryGetActiveDestination(
                    out var destination))
            {
                return false;
            }

            var delta = destination - transform.position;
            delta.y = 0f;
            var arrivalTolerance = Mathf.Max(0.01f, tolerance);
            return delta.sqrMagnitude <= arrivalTolerance * arrivalTolerance;
        }

        public void StopSpecialEncounterNavigation()
        {
            if (!_specialEncounterOverrideActive)
            {
                return;
            }

            _navigation?.Stop();
        }

        public void FaceSpecialEncounterPoint(
            Vector3 point,
            float maxDegreesDelta)
        {
            if (!_specialEncounterOverrideActive)
            {
                return;
            }

            var direction = point - transform.position;
            direction.y = 0f;
            if (direction.sqrMagnitude <= 0.0001f)
            {
                return;
            }

            var targetRotation = Quaternion.LookRotation(
                direction.normalized,
                Vector3.up);
            transform.rotation = Quaternion.RotateTowards(
                transform.rotation,
                targetRotation,
                Mathf.Max(
                    0f,
                    maxDegreesDelta));
        }

        public bool TrySetPatrolRegionEdgeOpen(int fromRegionId, int toRegionId, bool open)
        {
            if (fromRegionId <= 0 || toRegionId <= 0 || !EnsureStalkerSpatialRuntimeInitialized())
            {
                return false;
            }

            var from = new RegionId(fromRegionId);
            var to = new RegionId(toRegionId);
            var affectsCurrentRoute = !open && IsTopologyEdgeRelevantToCurrentNavigation(from, to);
            var changed = _regionGraph.TrySetEdgeOpen(from, to, open);
            if (changed)
            {
                _strategicPatrolRuntime?.InvalidateTopology();
            }

            if (!changed || open)
            {
                if (changed && open && currentState == StalkerState.SEARCH)
                {
                    _searchCandidatePlanningExhausted = false;
                }

                return changed;
            }

            if (affectsCurrentRoute)
            {
                HandleTopologyBlockedByDoor();
            }

            return true;
        }

        public bool BeginStrategicPatrolMatch(
            Guid matchId)
        {
            if (!useSmartPatrolDirector
                || matchId == Guid.Empty
                || !EnsureRoomSweepPatrolInitialized()
                || _strategicPatrolRuntime == null)
            {
                return false;
            }

            _strategicPatrolRuntime.BeginMatch(
                matchId);
            _nextCrowdedPatrolRefreshSeconds = 0d;
            _crowdedPatrolTargetRegion = RegionId.Invalid;

            return true;
        }

        public void ResetStrategicPatrolRuntime()
        {
            _strategicPatrolRuntime?.ResetForMatch();
            _nextCrowdedPatrolRefreshSeconds = 0d;
            _crowdedPatrolTargetRegion = RegionId.Invalid;
        }

        public bool TryResolveStrategicActivityRoom(
            Vector3 worldPosition,
            out ActivityRoomKey room)
        {
            room = ActivityRoomKey.Invalid;
            if (!useSmartPatrolDirector
                || !EnsureRoomSweepPatrolInitialized()
                || _strategicPatrolRuntime == null
                || !TryResolveNearestSpatialNode(worldPosition, out var nodeId)
                || !_regionGraph.TryGetRegionForNode(nodeId, out var regionId))
            {
                return false;
            }

            if (_patrolZone != RegionSemanticZone.Unknown
                && (!_regionGraph.TryGetNodeSemanticMetadata(nodeId, out var metadata)
                    || metadata.Zone != _patrolZone))
            {
                return false;
            }

            return _strategicPatrolRuntime.RoomIndex.TryGetAreaForRegion(
                regionId,
                out room);
        }

        public void ApplyStrategicWorldFrame(StalkerStrategicWorldFrame frame)
        {
            if (frame == null
                || !useSmartPatrolDirector
                || !EnsureRoomSweepPatrolInitialized()
                || _strategicPatrolRuntime == null)
            {
                return;
            }

            _strategicPatrolRuntime.ApplyFrame(frame, currentState);
        }

        public void ConfigurePhase4AttackAcceptanceDiagnostics(
            float detectionMeterFullValue,
            float detectionFillRateValue,
            float attackRangeValue,
            float attackWindupValue,
            float attackRecoveryValue,
            IPlayerAttackConsequenceSink consequenceSink)
        {
            detectionMeterFull = Mathf.Max(0.0001f, detectionMeterFullValue);
            detectionFillRate = Mathf.Max(0f, detectionFillRateValue);
            attackRange = Mathf.Max(0f, attackRangeValue);
            attackWindup = Mathf.Max(0f, attackWindupValue);
            attackRecovery = Mathf.Max(0f, attackRecoveryValue);
            AttackConsequenceSink = consequenceSink;
        }

        public void ConfigurePatrolVariation(
            int variationSeed,
            int nearOptimalHopSlack = 1)
        {
            var clampedSlack =
                System.Math.Max(0, nearOptimalHopSlack);

            if (_hasPatrolVariationSeed
                && _patrolVariationSeed == variationSeed
                && _patrolNearOptimalHopSlack == clampedSlack)
            {
                return;
            }

            _hasPatrolVariationSeed = true;
            _patrolVariationSeed = variationSeed;
            _patrolNearOptimalHopSlack = clampedSlack;

            if (_roomSweepPlanner != null)
            {
                _roomSweepPlanner.ConfigureVariation(
                    _patrolVariationSeed);
            }

            if (_roomSweepCoverageMemory != null
                && _regionGraph != null)
            {
                _roomSweepGlobalPlanner =
                    new RoomSweepGlobalPlanner(
                        _regionGraph,
                        _roomSweepCoverageMemory,
                        _patrolVariationSeed,
                        _patrolNearOptimalHopSlack);
                _roomSweepGlobalPlanner.ConfigureZone(_patrolZone);

                _strategicPatrolRuntime?.ConfigureVariationSeed(
                    _patrolVariationSeed);
                EnsureStrategicPatrolRuntimeInitialized();
            }
        }

        public void ConfigureRegionGraph(RegionGraphAsset asset, RegionSemanticZone zone)
        {
            if (asset == null) throw new ArgumentNullException(nameof(asset));
            if (zone == RegionSemanticZone.Unknown || zone == RegionSemanticZone.Isolated)
                throw new ArgumentOutOfRangeException(nameof(zone));
            if (_regionGraph != null || _spatialPatrolGraph != null)
                throw new InvalidOperationException("Configure the RegionGraph before AI initialization.");

            regionGraphAsset = asset;
            ConfigurePatrolZone(zone);
        }

        public void ConfigurePatrolZone(RegionSemanticZone zone)
        {
            _patrolZone = zone;
            _roomSweepGlobalPlanner?.ConfigureZone(zone);
        }

        public bool CanPursueCoreCarrierAt(Vector3 position) =>
            IsPositionInsidePatrolZone(position);

        public bool IsPositionInsidePatrolZone(Vector3 position)
        {
            if (_patrolZone == RegionSemanticZone.Unknown)
            {
                return true;
            }

            if ((_spatialPatrolGraph == null
                    || _spatialPatrolGraph.IsEmpty
                    || _regionGraph == null)
                && !EnsureStalkerSpatialRuntimeInitialized())
            {
                return false;
            }

            return TryResolveNearestSpatialNode(position, out var nodeId)
                && _regionGraph != null
                && _regionGraph.TryGetNodeSemanticMetadata(nodeId, out var metadata)
                && metadata.Zone == _patrolZone;
        }

        public void ApplyScenarioMonsterParameters(ScenarioMonsterParameters parameters, bool managedFixed = false)
        {
            _scenarioMonsterParameters = parameters ?? throw new System.ArgumentNullException(nameof(parameters));
            _hasScenarioMonsterParameters = true;
            _managedFixedMonsterParameters = managedFixed;
            ApplyMovementSpeedForCurrentState();
        }

        public void ClearScenarioMonsterParameters()
        {
            if (!_hasScenarioMonsterParameters
                && _scenarioMonsterParameters == null)
            {
                return;
            }

            _scenarioMonsterParameters = null;
            _hasScenarioMonsterParameters = false;
            _managedFixedMonsterParameters = false;

            ApplyMovementSpeedForCurrentState();
        }

        public void SetAEDv2ProfileOwnership(bool enabled)
        {
            _aedv2ProfileOwnsTuning = enabled;
        }

        public void ApplyAEDv2Pacing(float postChase, float postAttack, float sameRoom)
        {
            smartPatrolSettings ??= new StalkerSmartPatrolSettings();
            smartPatrolSettings.SetAEDv2Pacing(postChase, postAttack, sameRoom);
        }

        public void ApplyMatchDifficulty(MatchDifficultyProfile profile)
        {
            patrolSpeed = Mathf.Max(0f, profile.PatrolSpeed);
            chaseSpeed = Mathf.Max(0f, profile.ChaseSpeed);
            detectionDurationSeconds = Mathf.Max(0.05f, profile.DetectionDurationSeconds);
            detectionDecayDurationSeconds = Mathf.Max(0.05f, profile.DetectionDecayDurationSeconds);
            searchDuration = Mathf.Max(0f, profile.SearchDurationSeconds);
            attackRange = Mathf.Max(0f, profile.AttackRange);
            attackWindup = Mathf.Max(0f, profile.AttackWindupSeconds);
            attackRecovery = Mathf.Max(0f, profile.AttackRecoverySeconds);
            stalkerDoorBreakDurationSeconds = Mathf.Max(0.01f, profile.DoorBreakDurationSeconds);
            smartPatrolSettings ??= new StalkerSmartPatrolSettings();
            smartPatrolSettings.SetSeekPlayersAfterSeconds(profile.SeekPlayersAfterSeconds);
            SyncDetectionRatesFromDurations();
            ApplyMovementSpeedForCurrentState();
        }

            private void OnValidate()
            {
                SyncDetectionRatesFromDurations();
            }

            private void SyncDetectionRatesFromDurations()
            {
                detectionDurationSeconds =
                    Mathf.Max(
                        0.05f,
                        detectionDurationSeconds);

                detectionDecayDurationSeconds =
                    Mathf.Max(
                        0.05f,
                        detectionDecayDurationSeconds);

                var meterFull =
                    GetDetectionMeterFull();

                detectionFillRate =
                    meterFull
                    / detectionDurationSeconds;

                detectionDecayRate =
                    meterFull
                    / detectionDecayDurationSeconds;
            }

            private void Awake()
            {
                InitializeNavigation();
                InitializeHidingInvestigation();
            }

        private void OnEnable()
        {
            InitializeNavigation();
            InitializeHidingInvestigation();
            _hearingMemory.Reset();
            _hideSpotMemory.Reset();
            _v02KnownHidePlayers.Clear();
            _targetHistoryMemory.Reset();
            ResetHideSpotRevealGrace();
            _vehicleInvestigationLocked = false;
            _vehicleNoiseIgnoreUntilSeconds = 0d;
            _hasActiveHeardNoiseType = false;
            _filteredHearingObservations.Clear();
            _detectWasDecaying = false;
            _detectDecayUntilByPlayer.Clear();
        }

        private void OnDisable()
        {
            EndDetectRotationControl();
        }

        private void Update()
        {
            LogRoomSweepSuppressLegacyGateOnce();
            if (SuppressLegacyUpdateSimulation)
            {
                return;
            }

            // Temporary migration facade for spike scenes until authoritative runtime drives Simulate.
            var legacyStep = new AiSimulationStep(
                new AiSimulationTime(_legacySimulationTick, Time.time),
                Time.deltaTime);
            _legacySimulationTick++;

            Simulate(new StalkerSimulationInput(
                legacyStep,
                null));
        }

        public bool Simulate(StalkerSimulationInput input)
        {
            if (!input.Step.IsValid || _isSimulating)
            {
                return false;
            }

            _isSimulating = true;
            _currentSimulationDeltaSeconds = input.Step.DeltaSeconds;
            _currentSimulationSeconds = input.Step.Time.Seconds;
            _currentSimulationStep = input.Step;
            _currentVisibleTargetCandidates =
                input.VisibleTargetCandidates;
            _currentVisibleObjectiveCarrierIds =
                input.VisibleObjectiveCarrierIds;

            _currentTargetStatuses =
                input.TargetStatuses;
            var coreCarrierRoom = ActivityRoomKey.Invalid;
            if (input.SustainedCoreCarrier.HasValue
                && input.SustainedCoreCarrier.Value.TargetSample != null)
            {
                TryResolveStrategicActivityRoom(
                    input.SustainedCoreCarrier.Value.TargetSample.position,
                    out coreCarrierRoom);
            }
            _strategicPatrolRuntime?.SetCoreCarrierRoom(coreCarrierRoom);

            _currentAttackTargetSnapshot =
                input.CurrentAttackTargetSnapshot;

            _currentHearingObservations =
                input.HearingObservations;
            _currentFlashlightObservations = input.FlashlightObservations;

            _currentHearingEvaluationTimeUtc =
                input.HearingEvaluationTimeUtc;

            try
            {
                ApplyMovementSpeedForCurrentState();
                if (_specialEncounterOverrideActive)
                {
                    _stationaryRecovery.Reset();
                    //
                    // Special Encounter temporarily owns tactical movement.
                    // Perception input has already been copied into the
                    // current authoritative frame above, but the normal
                    // six-state FSM must not advance.
                    //
                    _navigation?.TickProgress(
                        CurrentSimulationDeltaSeconds);
                }
                else
                {
                    if (_navigation?.GetPathStatus() == NavigationPathStatus.AgentNotOnNavMesh)
                        TickNavigationRecovery();
                    TickCurrentState();
                    TryBeginFlashlightInvestigationFromCurrentFrame();
                    TryBeginHeardNoiseSearchFromCurrentFrame();
                    TryUpdateHeardNoiseSearchFromCurrentFrame();
                    _navigation?.TickProgress(
                        CurrentSimulationDeltaSeconds);
                    TickStationaryRecovery();
                    TickNavigationRecovery();
                }

                // Learn the current legal visual frame only after all target
                // decisions for this simulation step have completed.
                // This must continue even during Special Encounter so the
                // authoritative visual frame remains current.
                if (_currentVisibleTargetCandidates != null)
                {
                    _targetHistoryMemory.RecordVisibleFrame(
                        _currentVisibleTargetCandidates);
                }

                return true;
            }
            finally
            {
                if (currentState != StalkerState.DETECT)
                {
                    EndDetectRotationControl();
                }

                _currentVisibleTargetCandidates = null;
                _currentVisibleObjectiveCarrierIds = null;
                _currentTargetStatuses = null;
                _currentAttackTargetSnapshot = null;
                _currentHearingObservations = null;
                _currentFlashlightObservations = null;
                _currentHearingEvaluationTimeUtc =
                    default;
                _currentSimulationStep = AiSimulationStep.Invalid;
                _currentSimulationDeltaSeconds = 0f;
                _currentSimulationSeconds = 0d;
                _isSimulating = false;
            }
        }

        private void TickCurrentState()
        {
            if (TickHideSpotRevealGrace())
            {
                return;
            }

            //
            // An already-running Punch interaction owns this tick.
            //
            if (TickWorldInteraction())
            {
                return;
            }

            //
            // Proactively detect a closed/jammed door before the
            // NavMeshAgent physically reaches it.
            //
            // Closed doors intentionally do not carve the NavMesh,
            // therefore waiting for a navigation failure is not
            // sufficient: the path itself may still be considered valid.
            //
            if (TryBeginWorldInteractionForCurrentNavigation(
                    NavigationFailureReason.DoorBlocked))
            {
                return;
            }

            switch (currentState)
            {
                case StalkerState.PATROL:
                    TickPatrol();
                    if (HasTypedTargetFrame)
                    {
                        TryAcquireTypedDetectionTargetFromVisibleFrame();
                    }
                    else
                    {
                        TryAcquireDetectionTargetFromPatrol();
                    }
                    break;
                case StalkerState.DETECT:
                    TickDetect();
                    break;
                case StalkerState.CHASE:
                    TickChase();
                    break;
                case StalkerState.ATTACK:
                    TickAttack();
                    break;
                case StalkerState.RECOVER:
                    TickRecover();
                    break;
                case StalkerState.SEARCH:
                    TickSearch();
                    break;
            }
        }

        private void TickPatrol()
        {
            TickRoomSweepSpatialPatrol();
        }

        private void TickRoomSweepSpatialPatrol()
        {
            if (_roomSweepFallbackCandidates != null)
            {
                ActivateRoomSweepPatrolFallback();
                return;
            }

            if (_roomSweepFallbackNodeId >= 0)
            {
                if (_navigation != null
                    && _navigation.HasActiveDestination
                    && !_navigation.HasArrived())
                {
                    return;
                }

                if (_navigation != null && _navigation.HasActiveDestination)
                {
                    if (UseFloodedPurgePatrol && _navigation.HasArrived()
                        && _spatialPatrolGraph.TryGetNode(_roomSweepFallbackNodeId, out var visitedNode))
                        _floodedPatrolVisits[FloodedPatrolSector(visitedNode.Position)] = ++_floodedPatrolVisitSequence;
                    MarkRoomSweepDestinationReached();
                }
                _rejectedRoomSweepFallbackNodeIds.Add(_roomSweepFallbackNodeId);
                _roomSweepFallbackNodeId = -1;
                _navigation?.Stop();
                ClearRoomSweepDestination();
            }

            LogRoomSweepNavigationGateOnce();
            if (!CanUseNavigation())
            {
                _navigation?.ClearDestinationCache();
                return;
            }

            if (!EnsureRoomSweepPatrolInitialized() || UseFloodedPurgePatrol)
            {
                ActivateRoomSweepPatrolFallback();
                return;
            }

            if (RefreshCrowdedPatrolDestination())
            {
                return;
            }

            if (_roomSweepSelfProbeScanActive)
            {
                TickRoomSweepSelfProbeScan();
                return;
            }

            if (_navigation.HasActiveDestination)
            {
                if (!_navigation.HasArrived())
                {
                    if (TryCancelCompletedActiveRoomSweepProbe())
                    {
                        if (!SetRoomSweepPatrolDestination())
                        {
                            ActivateRoomSweepPatrolFallback();
                        }
                    }

                    return;
                }

                MarkRoomSweepDestinationReached();
                if (_roomSweepSelfProbeScanActive) return;
            }

            if (!SetRoomSweepPatrolDestination())
            {
                ActivateRoomSweepPatrolFallback();
            }
        }

        private void TryAcquireDetectionTargetFromPatrol()
        {
            if (!TryGetVisibleSpikeCandidate(out var visibleCandidate))
            {
                return;
            }

            detectionTarget = visibleCandidate;
            detectionMeter = 0f;
            _detectMinimumHoldRemaining = 0f;
            if (PurgeTier == 0 || (UseFloodedPurgePatrol && _purgeHunting)) PromoteDetectionTargetToCurrentTarget(visibleCandidate.position);
            else EnterDetectState();
        }

        private bool TryAcquireTypedDetectionTargetFromVisibleFrame()
        {
            if (!TrySelectTypedDetectionTargetFromVisibleFrame(
                    PlayerId.Invalid,
                    out var selectedObservation))
            {
                return false;
            }

            return TryBeginTypedDetection(selectedObservation);
        }

        private bool TrySelectTypedDetectionTargetFromVisibleFrame(
            PlayerId excludedPlayerId,
            out VisionObservation selectedObservation)
        {
            selectedObservation = default;
            if (_currentVisibleTargetCandidates == null) return false;

            var simulationTime = GetCurrentSimulationTime();
            StalkerTargetPolicySignalBuilder.Build(
                _currentVisibleTargetCandidates,
                _currentVisibleObjectiveCarrierIds,
                simulationTime,
                _targetHistoryMemory,
                _targetPolicyCandidates);

            _targetPolicyCandidates.RemoveAll(
                candidate =>
                    (excludedPlayerId.IsValid
                     && candidate.PlayerId == excludedPlayerId)
                    || IsPlayerPressureBlocked(candidate.PlayerId, simulationTime));

            return AdaptiveStalkerTargetPolicy.TrySelectV02Target(
                _targetPolicyCandidates,
                V02TargetTiers,
                out selectedObservation);
        }

        private bool TryBeginTypedDetection(VisionObservation selectedObservation)
        {
            if (PurgeTier < 0 && TryConsumeDetectionDecay(selectedObservation.PlayerId))
            {
                _memory.SetDetectionTarget(selectedObservation.PlayerId);
                if (!_memory.TryAcceptDetectionTargetObservation(selectedObservation))
                {
                    ClearDetectionContext();
                    currentState = StalkerState.PATROL;
                    SetCurrentPatrolDestination();
                    return false;
                }

                detectionTarget = null;
                currentTarget = null;
                detectionMeter = 0f;
                _detectMinimumHoldRemaining = 0f;
                PromoteDetectionTargetToCurrentTarget(selectedObservation);
                return true;
            }

            _memory.SetDetectionTarget(
                selectedObservation.PlayerId);

            if (!_memory.TryAcceptDetectionTargetObservation(
                    selectedObservation))
            {
                ClearDetectionContext();
                currentState = StalkerState.PATROL;
                SetCurrentPatrolDestination();
                return false;
            }

            var simulationTime = GetCurrentSimulationTime();

            // Only a successfully accepted acquisition may influence
            // adaptive target history.
            _targetHistoryMemory.RecordTargetAcquired(
                selectedObservation.PlayerId,
                simulationTime);

            var pressure =
                AddPlayerPressure(
                    selectedObservation.PlayerId,
                    playerPressureAcquireGain,
                    "target-acquired");

            if (pressure >= playerPressureStopThreshold)
            {
                DisengagePressuredPlayer(
                    selectedObservation.PlayerId,
                    "target-acquired");

                return false;
            }

            detectionTarget = null;
            currentTarget = null;
            detectionMeter = 0f;
            _detectMinimumHoldRemaining = 0f;
            if (PurgeTier == 0 || (UseFloodedPurgePatrol && _purgeHunting)) PromoteDetectionTargetToCurrentTarget(selectedObservation);
            else EnterDetectState();
            return true;
        }

        private void RememberDetectionDecay(PlayerId playerId, float meter)
        {
            if (!playerId.IsValid) return;
            meter = ClampDetectionMeter(meter);
            if (meter <= 0f)
            {
                _detectDecayUntilByPlayer.Remove(playerId);
                return;
            }

            var decayRate = GetDetectionDecayRate();
            _detectDecayUntilByPlayer[playerId] =
                decayRate <= 0f
                    ? double.PositiveInfinity
                    : _currentSimulationSeconds + meter / decayRate;
        }

        private bool TryConsumeDetectionDecay(PlayerId playerId)
        {
            if (!playerId.IsValid
                || !_detectDecayUntilByPlayer.TryGetValue(playerId, out var decayUntil))
            {
                return false;
            }

            if (!double.IsPositiveInfinity(decayUntil)
                && _currentSimulationSeconds >= decayUntil)
            {
                _detectDecayUntilByPlayer.Remove(playerId);
                return false;
            }

            _detectDecayUntilByPlayer.Remove(playerId);
            return true;
        }

        private void TickDetect()
        {
            if (HasTypedTargetFrame)
            {
                TickDetectTyped();
                return;
            }

            _detectMinimumHoldRemaining =
                Mathf.Max(
                    0f,
                    _detectMinimumHoldRemaining
                        - CurrentSimulationDeltaSeconds);

            if (detectionTarget == null)
            {
                ClearDetectionContext();
                currentState = StalkerState.PATROL;
                SetCurrentPatrolDestination();
                return;
            }

            if (TryGetVisibleDetectionTargetObservation(out var observedPosition))
            {
                FaceDetectObservedPosition(observedPosition);
                if (PurgeTier == 0 && (observedPosition - transform.position).sqrMagnitude <= 4f)
                { PromoteDetectionTargetToCurrentTarget(observedPosition); EnterAttack(); return; }

                if (PurgeTier < 0 && _detectWasDecaying && detectionMeter > 0f)
                {
                    PromoteDetectionTargetToCurrentTarget(observedPosition);
                    return;
                }

                detectionMeter += GetDetectionFillRate() * CurrentSimulationDeltaSeconds;
                detectionMeter = ClampDetectionMeter(detectionMeter);

            if (detectionMeter >= GetDetectionMeterFull()
                    && _detectMinimumHoldRemaining <= 0f)
                {
                    PromoteDetectionTargetToCurrentTarget(observedPosition);
                }

                return;
            }

            detectionMeter -= GetDetectionDecayRate() * CurrentSimulationDeltaSeconds;
            detectionMeter = ClampDetectionMeter(detectionMeter);
            _detectWasDecaying = detectionMeter > 0f;

            if (detectionMeter <= 0f)
            {
                ClearDetectionContext();
                currentState = StalkerState.PATROL;
                SetCurrentPatrolDestination();
            }
        }

        private void TickDetectTyped()
        {
            _detectMinimumHoldRemaining =
                Mathf.Max(
                    0f,
                    _detectMinimumHoldRemaining
                        - CurrentSimulationDeltaSeconds);

            var detectionTargetId = _memory.DetectionTargetId;
            if (!detectionTargetId.IsValid)
            {
                InvalidateDetectionTarget();
                return;
            }

            if (!TryGetUniqueTargetStatus(detectionTargetId, out var status))
            {
                InvalidateDetectionTarget();
                return;
            }

            if (!status.Eligible)
            {
                ClearDetectionContext();
                if (!TryAcquireTypedDetectionTargetFromVisibleFrame())
                {
                    currentState = StalkerState.PATROL;
                    SetCurrentPatrolDestination();
                }

                return;
            }

            if (TryGetUniqueVisibleTargetCandidate(detectionTargetId, out var candidate, out var hasDuplicate))
            {
                if (!candidate.Eligibility.Eligible)
                {
                    InvalidateDetectionTarget();
                    return;
                }

                var observation = candidate.Observation;
                if (!_memory.TryAcceptDetectionTargetObservation(observation))
                {
                    InvalidateDetectionTarget();
                    return;
                }

                FaceDetectObservedPosition(observation.ObservedPosition);
                if (PurgeTier == 0 && (observation.ObservedPosition - transform.position).sqrMagnitude <= 4f)
                { PromoteDetectionTargetToCurrentTarget(observation); EnterAttack(); return; }

                if (PurgeTier < 0 && _detectWasDecaying
                    && detectionMeter > 0f)
                {
                    PromoteDetectionTargetToCurrentTarget(observation);
                    return;
                }

                detectionMeter += GetDetectionFillRate() * CurrentSimulationDeltaSeconds;
                detectionMeter = ClampDetectionMeter(detectionMeter);
                _memory.SetDetectionMeter(detectionMeter);
            if (detectionMeter >= GetDetectionMeterFull()
                    && _detectMinimumHoldRemaining <= 0f)
                {
                    PromoteDetectionTargetToCurrentTarget(observation);
                }

                return;
            }

            if (hasDuplicate)
            {
                InvalidateDetectionTarget();
                return;
            }

            detectionMeter -=
                GetDetectionDecayRate()
                * CurrentSimulationDeltaSeconds;

            detectionMeter =
                ClampDetectionMeter(
                    detectionMeter);

            _memory.SetDetectionMeter(
                detectionMeter);
            _detectWasDecaying = detectionMeter > 0f;

            if (detectionMeter > 0f)
            {
                RememberDetectionDecay(detectionTargetId, detectionMeter);
            }
            else
            {
                _detectDecayUntilByPlayer.Remove(detectionTargetId);
            }

            if (TrySelectTypedDetectionTargetFromVisibleFrame(
                    detectionTargetId,
                    out var nextObservation))
            {
                if (detectionMeter > 0f)
                {
                    RememberDetectionDecay(
                        detectionTargetId,
                        detectionMeter);
                }
                else
                {
                    _detectDecayUntilByPlayer.Remove(
                        detectionTargetId);
                }

                ClearDetectionContext();

                TryBeginTypedDetection(
                    nextObservation);
                return;
            }

            if (detectionMeter <= 0f)
            {
                InvalidateDetectionTarget();
            }
        }

        private void EnterDetectState()
        {
            if (PurgeTier >= 0) _detectMinimumHoldRemaining = Mathf.Min(_detectMinimumHoldRemaining, PurgeDetectSeconds);
            _detectWasDecaying = false;
            currentState = StalkerState.DETECT;
            StopAgentPath();
            BeginDetectRotationControl();
        }

        private void BeginDetectRotationControl()
        {
            if (_detectRotationOwnershipCaptured)
            {
                return;
            }

            var agent = GetComponent<NavMeshAgent>();
            if (agent == null)
            {
                return;
            }

            _detectPreviousAgentUpdateRotation = agent.updateRotation;
            _detectRotationOwnershipCaptured = true;
            agent.updateRotation = false;
        }

        private void EndDetectRotationControl()
        {
            if (!_detectRotationOwnershipCaptured)
            {
                return;
            }

            var agent = GetComponent<NavMeshAgent>();
            if (agent != null)
            {
                agent.updateRotation = _detectPreviousAgentUpdateRotation;
            }

            _detectRotationOwnershipCaptured = false;
        }

        private void FaceDetectObservedPosition(Vector3 observedPosition)
        {
            var direction = observedPosition - transform.position;
            direction.y = 0f;
            if (direction.sqrMagnitude <= 0.0001f)
            {
                return;
            }

            var targetRotation = Quaternion.LookRotation(
                direction.normalized,
                Vector3.up);
            transform.rotation = Quaternion.RotateTowards(
                transform.rotation,
                targetRotation,
                Mathf.Max(0f, detectTurnSpeedDegrees)
                    * CurrentSimulationDeltaSeconds);
        }

        private bool TryGetVisibleSpikeCandidate(out Transform visibleCandidate)
        {
            visibleCandidate = null;

            if (visionSensor == null || visionSensor.Candidate == null)
            {
                return false;
            }

            if (!visionSensor.RefreshVisibility())
            {
                return false;
            }

            visibleCandidate = visionSensor.Candidate;
            return visibleCandidate != null;
        }

        private bool TryGetVisibleDetectionTargetObservation(out Vector3 observedPosition)
        {
            observedPosition = default;

            if (visionSensor == null || visionSensor.Candidate != detectionTarget)
            {
                return false;
            }

            if (!visionSensor.RefreshVisibility())
            {
                return false;
            }

            observedPosition = visionSensor.LastObservedPosition;
            return true;
        }

        private void PromoteDetectionTargetToCurrentTarget(Vector3 observedPosition)
        {
            _detectWasDecaying = false;
            currentTarget = detectionTarget;
            lastKnownPosition = observedPosition;
            detectionTarget = null;
            detectionMeter = 0f;
            currentState = StalkerState.CHASE;
            StopAgentPath();
        }

        private void PromoteDetectionTargetToCurrentTarget(VisionObservation observation)
        {
            _detectDecayUntilByPlayer.Remove(observation.PlayerId);
            _detectWasDecaying = false;
            _memory.SetCurrentTarget(observation.PlayerId);
            _memory.TryAcceptCurrentTargetObservation(observation);
            _memory.ClearDetectionTarget();
            currentTarget = null;
            detectionTarget = null;
            detectionMeter = 0f;
            lastKnownPosition = _memory.LastKnownPosition;
            currentState = StalkerState.CHASE;
            StopAgentPath();
        }

        private void TickChase()
        {
            if (HasTypedTargetFrame)
            {
                TickChaseTyped();
                return;
            }

            if (currentTarget == null)
            {
                ClearTargetContext();
                currentState = StalkerState.PATROL;
                SetCurrentPatrolDestination();
                return;
            }

            if (!TryGetVisibleCurrentTargetObservation(out var observedPosition))
            {
                RuntimeLog.Log(
                    RuntimeLogCategory.StalkerHideFlow,
                    $"[STK_HIDE_FLOW][CHASE_LOST] " +
                    $"target={_memory.CurrentTargetId} " +
                    $"lkp={_memory.LastKnownPosition} " +
                    $"stalker={transform.position} " +
                    $"grace={_chaseVisualLossElapsed:F2}/{chaseVisualLossGraceSeconds:F2}",
                    this);

                if (ShouldHoldChaseDuringTransientVisionLoss())
                {
                    return;
                }

                RuntimeLog.Log(
                    RuntimeLogCategory.StalkerHideFlow,
                    $"[STK_HIDE_FLOW][ENTER_SEARCH] " +
                    $"target={_memory.CurrentTargetId} " +
                    $"lkp={_memory.LastKnownPosition} " +
                    $"stalker={transform.position}",
                    this);

                EnterSearch();
                return;
            }

            _chaseVisualLossElapsed = 0f;
            lastKnownPosition = observedPosition;
            if (IsWithinAttackRange(observedPosition) && !PurgeUvContactActive)
            {
                EnterAttack();
                return;
            }

            SetChaseDestination(observedPosition);
        }

        private void TickChaseTyped()
        {
            var currentTargetId = _memory.CurrentTargetId;
            if (!currentTargetId.IsValid)
            {
                InvalidateCurrentTarget();
                return;
            }

            if (!TryGetUniqueTargetStatusDetail(currentTargetId, out var status))
            {
                InvalidateCurrentTarget();
                return;
            }

            if (status.IsHidden)
            {
                if (_memory.HasLastKnownPosition)
                {
                    EnterSearch();
                    return;
                }

                InvalidateCurrentTarget();
                return;
            }

            if (!status.Eligibility.Eligible)
            {
                ClearTargetContext();
                if (EchoProtocol.Salvage.SalvageSite.IsActive) StopAgentPath();
                if (!TryAcquireTypedDetectionTargetFromVisibleFrame())
                {
                    currentState = StalkerState.PATROL;
                    SetCurrentPatrolDestination();
                }

                return;
            }

            if (TryStartSalvageMelee(currentTargetId)) return;

            if (TryGetUniqueVisibleTargetCandidate(currentTargetId, out var candidate, out var hasDuplicate))
            {
                if (!candidate.Eligibility.Eligible)
                {
                    InvalidateCurrentTarget();
                    return;
                }

                var observation = candidate.Observation;
                if (!_memory.TryAcceptCurrentTargetObservation(observation))
                {
                    InvalidateCurrentTarget();
                    return;
                }

                _chaseVisualLossElapsed = 0f;

                lastKnownPosition = _memory.LastKnownPosition;
                if (currentTargetId != _purgeAssignedTarget && TryRetargetDuringChase(
                        currentTargetId,
                        observation))
                {
                    return;
                }

                if (!EchoProtocol.Salvage.SalvageSite.IsActive
                    && IsWithinAttackRange(observation.ObservedPosition) && !PurgeUvContactActive)
                {
                    LogChaseRuntimeDiagnostic(
                        "VISIBLE_ATTACK_RANGE",
                        true,
                        observation.ObservedPosition,
                        true);

                    EnterAttack();
                    return;
                }

                SetChaseDestination(observation.ObservedPosition);

                LogChaseRuntimeDiagnostic(
                    "VISIBLE",
                    true,
                    observation.ObservedPosition);

                return;
            }

            if (hasDuplicate)
            {
                InvalidateCurrentTarget();
                return;
            }

            if (UseFloodedPurgePatrol && _purgeHunting && currentTargetId == _purgeAssignedTarget)
            {
                SetChaseDestination(_purgeAssignedPosition);
                return;
            }

            var holdChase =
                ShouldHoldChaseDuringTransientVisionLoss();

            var rememberedPosition =
                _memory.HasLastKnownPosition
                    ? _memory.LastKnownPosition
                    : lastKnownPosition;

            LogChaseRuntimeDiagnostic(
                holdChase
                    ? "VISION_LOSS_GRACE"
                    : "VISION_LOSS_EXPIRED",
                false,
                rememberedPosition,
                !holdChase);

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][CHASE_LOST] " +
                $"target={_memory.CurrentTargetId} " +
                $"lkp={_memory.LastKnownPosition} " +
                $"stalker={transform.position} " +
                $"grace={_chaseVisualLossElapsed:F2}/{chaseVisualLossGraceSeconds:F2}",
                this);

            if (holdChase)
            {
                return;
            }

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][ENTER_SEARCH] " +
                $"target={_memory.CurrentTargetId} " +
                $"lkp={_memory.LastKnownPosition} " +
                $"stalker={transform.position}",
                this);

            EnterSearch();
        }

        private void EnterAttack()
        {
            if (PurgeUvContactActive) return;
            if (_purgeControlled && !_purgeHunting && PurgeTier != 0) { EndSpecialEncounterOverrideToPatrol(); return; }
            currentState = StalkerState.ATTACK;
            attackElapsedTime = 0f;
            lastAttackResult = StalkerAttackResult.None;
            if (HasTypedTargetFrame && _memory.CurrentTargetId.IsValid)
            {
                _attackController.BeginAttack(true, _memory.CurrentTargetId, _currentSimulationStep);
            }
        }

        private bool TryStartSalvageMelee(PlayerId targetId)
        {
            if (_currentAttackTargetSnapshot is not { } target || !target.CanRepeatSalvageMelee
                || !target.IsUsableForHit(targetId) || !IsWithinAttackRange(target.AuthoritativePosition)) return false;
            StopAgentPath();
            FaceDetectObservedPosition(target.AuthoritativePosition);
            EnterAttack();
            return true;
        }

        private void TickAttack()
        {
            if (HasTypedTargetFrame || _attackController.HasActiveEpisode)
            {
                TickAttackTyped();
                return;
            }

            if (currentTarget == null)
            {
                lastAttackResult = StalkerAttackResult.Miss;
                EnterRecover();
                return;
            }

            attackElapsedTime += CurrentSimulationDeltaSeconds;
            if (attackElapsedTime < GetAttackWindup())
            {
                return;
            }

            ResolveAttackHitMoment();
            EnterRecover();
        }

        private void TickAttackTyped()
        {
            if (!_attackController.HasActiveEpisode)
            {
                if (!_memory.CurrentTargetId.IsValid)
                {
                    lastAttackResult = StalkerAttackResult.Miss;
                    EnterRecover();
                    return;
                }

                _attackController.BeginAttack(true, _memory.CurrentTargetId, _currentSimulationStep);
            }

            var targetId =
                _attackController.AttackTargetId;

            if (!targetId.IsValid
                || !TryGetUniqueTargetStatusDetail(
                    targetId,
                    out var status))
            {
                _attackController.ClearActiveEpisode();

                lastAttackResult =
                    StalkerAttackResult.Miss;

                attackElapsedTime = 0f;

                InvalidateCurrentTarget();
                return;
            }

            if (!status.Eligibility.Eligible)
            {
                _attackController.ClearActiveEpisode();

                lastAttackResult =
                    StalkerAttackResult.Miss;

                attackElapsedTime = 0f;

                ClearTargetContext();
                if (EchoProtocol.Salvage.SalvageSite.IsActive) StopAgentPath();

                if (!TryAcquireTypedDetectionTargetFromVisibleFrame())
                {
                    currentState =
                        StalkerState.PATROL;

                    SetCurrentPatrolDestination();
                }

                return;
            }

            TrackAttackTargetDuringWindup(targetId);

            _attackController.AdvanceWindup(CurrentSimulationDeltaSeconds);
            attackElapsedTime = _attackController.ActiveEpisode.WindupElapsedSeconds;
            if (attackElapsedTime < GetAttackWindup())
            {
                return;
            }

            ResolveAttackHitMomentTyped();
            EnterRecover();
        }

        private void TrackAttackTargetDuringWindup(
            PlayerId targetId)
        {
            if (!targetId.IsValid)
            {
                return;
            }

            var remainingWindup =
                GetAttackWindup()
                - _attackController.ActiveEpisode
                    .WindupElapsedSeconds;

            if (remainingWindup
                <= AttackCommitWindowSeconds)
            {
                return;
            }

            if (!TryGetUniqueVisibleTargetCandidate(
                    targetId,
                    out var candidate,
                    out var hasDuplicate)
                || hasDuplicate
                || !candidate.Eligibility.Eligible)
            {
                return;
            }

            var observation =
                candidate.Observation;

            if (!_memory.TryAcceptCurrentTargetObservation(
                    observation))
            {
                return;
            }

            lastKnownPosition =
                _memory.LastKnownPosition;

            if (!EchoProtocol.Salvage.SalvageSite.IsActive)
                SetChaseDestination(observation.ObservedPosition);

            FaceDetectObservedPosition(
                observation.ObservedPosition);
        }

        private void ResolveAttackHitMoment()
        {
            if (currentTarget == null || !IsWithinAttackRange(currentTarget.position))
            {
                lastAttackResult = StalkerAttackResult.Miss;
                return;
            }

            lastAttackResult = StalkerAttackResult.Hit;
            PlayerDownState downState = currentTarget.GetComponentInParent<PlayerDownState>();
            if (downState != null)
            {
                downState.ApplyDamage(GetAttackDamage());
            }
        }

        private void ResolveAttackHitMomentTyped()
        {
            var snapshot = _currentAttackTargetSnapshot
                ?? StalkerAttackTargetSnapshot.Missing(_attackController.AttackTargetId);
            var result = _attackController.ResolveHitMoment(
                true,
                _attackController.ActiveEpisodeId,
                transform.position,
                GetAttackRange(),
                snapshot,
                AttackConsequenceSink,
                _currentSimulationStep);

            lastAttackResult = result == StalkerAttackResolutionResult.ResolvedHit
                ? StalkerAttackResult.Hit
                : StalkerAttackResult.Miss;
        }

        private void EnterRecover()
        {
            currentState = StalkerState.RECOVER;
            recoverElapsedTime = 0f;
            StopAgentPath();
        }

        private void TickRecover()
        {
            if (HasTypedTargetFrame || _memory.CurrentTargetId.IsValid || _attackController.HasActiveEpisode)
            {
                TickRecoverTyped();
                return;
            }

            recoverElapsedTime += CurrentSimulationDeltaSeconds;
            if (recoverElapsedTime < GetAttackRecovery())
            {
                return;
            }

            attackElapsedTime = 0f;
            recoverElapsedTime = 0f;
            _attackController.ClearActiveEpisode();

            if (currentTarget == null)
            {
                ClearTargetContext();
                currentState = StalkerState.PATROL;
                SetCurrentPatrolDestination();
                return;
            }

            if (TryGetVisibleCurrentTargetObservation(out var observedPosition))
            {
                lastKnownPosition = observedPosition;
                ResetChaseDestinationTracking();
                ResetNavigationRecoveryBudget();
                currentState = StalkerState.CHASE;
                SetChaseDestination(observedPosition);
                return;
            }

            EnterSearch();
        }

        private void TickRecoverTyped()
        {
            recoverElapsedTime += CurrentSimulationDeltaSeconds;

            var currentTargetId = _memory.CurrentTargetId;
            if (currentTargetId.IsValid
                && (!TryGetUniqueTargetStatusDetail(currentTargetId, out var inRecoveryStatus)
                    || (!inRecoveryStatus.IsHidden && !inRecoveryStatus.Eligibility.Eligible)))
            {
                _memory.ClearCurrentTarget();
                currentTargetId = PlayerId.Invalid;
            }

            if (recoverElapsedTime < GetAttackRecovery())
            {
                return;
            }

            attackElapsedTime = 0f;
            recoverElapsedTime = 0f;
            _attackController.ClearActiveEpisode();

            if (TryStartSalvageMelee(currentTargetId)) return;

            if (currentTargetId.IsValid
                && TryGetUniqueTargetStatusDetail(currentTargetId, out var status)
                && status.IsHidden)
            {
                if (_memory.HasLastKnownPosition)
                {
                    EnterSearch();
                    return;
                }
            }

            if (currentTargetId.IsValid
                && TryGetUniqueTargetStatusDetail(currentTargetId, out status)
                && status.Eligibility.Eligible)
            {
                if (TryGetUniqueVisibleTargetCandidate(currentTargetId, out var candidate, out var hasDuplicate)
                    && !hasDuplicate
                    && candidate.Eligibility.Eligible
                    && _memory.TryAcceptCurrentTargetObservation(candidate.Observation))
                {
                    lastKnownPosition = _memory.LastKnownPosition;
                    ResetChaseDestinationTracking();
                    ResetNavigationRecoveryBudget();
                    currentState = StalkerState.CHASE;
                    SetChaseDestination(candidate.Observation.ObservedPosition);
                    return;
                }

                if (_memory.HasLastKnownPosition)
                {
                    EnterSearch();
                    return;
                }
            }

            ClearTargetContext();
            if (TryAcquireTypedDetectionTargetFromVisibleFrame())
            {
                return;
            }

            currentState = StalkerState.PATROL;
            SetCurrentPatrolDestination();
        }

        private void TryBeginFlashlightInvestigationFromCurrentFrame()
        {
            if (_currentFlashlightObservations == null
                || _currentFlashlightObservations.Count == 0
                || _worldInteractionDriver.HasActiveInteraction)
            {
                return;
            }

            bool canStart = currentState == StalkerState.PATROL
                || (currentState == StalkerState.SEARCH
                    && _searchContext != null
                    && _searchContext.Source == StalkerSearchSource.HeardNoise);
            if (!canStart)
            {
                return;
            }

            foreach (StalkerFlashlightObservation clue in _currentFlashlightObservations)
            {
                if (clue.HasHideSpot && !_hideSpotAdapter.SuppressProtectedFlashlight(clue.HideSpotId)
                    && TryBeginKnownHideSpotFlashlightInvestigation(clue))
                {
                    return;
                }
            }

            bool hasBest = false;
            StalkerFlashlightObservation best = default;
            float bestDistance = float.PositiveInfinity;
            foreach (StalkerFlashlightObservation clue in _currentFlashlightObservations)
            {
                if (clue.IsHidden || clue.HasHideSpot && _hideSpotAdapter.SuppressProtectedFlashlight(clue.HideSpotId))
                {
                    continue;
                }

                float distance = (clue.CluePosition - transform.position).sqrMagnitude;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = clue;
                    hasBest = true;
                }
            }

            if (hasBest)
            {
                EnterFlashlightClueSearch(best);
            }
        }

        private bool TryBeginKnownHideSpotFlashlightInvestigation(StalkerFlashlightObservation clue)
        {
            if (!clue.HasHideSpot || visionSensor == null)
            {
                return false;
            }

            InitializeHidingInvestigation();
            if (_hidingInvestigation == null
                || _hideSpotAdapter.CollectCandidates(_hideSpotCandidates) <= 0)
            {
                return false;
            }

            foreach (StalkerHideSpotCandidate candidate in _hideSpotCandidates)
            {
                if (!candidate.IsValid || candidate.StableId != clue.HideSpotId
                    || !_hideSpotMemory.CanInspect(candidate.StableId, CurrentSimulationTimeSeconds))
                {
                    continue;
                }

                if (!visionSensor.CanSeePoint(clue.CluePosition))
                {
                    return false;
                }

                if (TryRequestSearchDestination(candidate.InspectPosition)
                    != NavigationEvaluationStatus.Complete)
                {
                    return false;
                }

                _hearingMemory.ClearNoiseInvestigation();
                ClearSearchRuntimeContext();
                ResetChaseDestinationTracking();
                ResetNavigationRecoveryBudget();
                currentState = StalkerState.SEARCH;
                searchElapsedTime = 0f;
                EnsureSearchContext(StalkerSearchSource.FlashlightClue,
                    candidate.Position, clue.BeamDirection);
                _hidingInvestigation.Begin(candidate);
                _hideSpotInspectionLogged = false;
                searchCandidateNodeId = -1;
                _blackboard.DestinationSpatialNodeId = -1;
                SetNavigationObjective(new StalkerNavigationObjectiveKey(
                    StalkerNavigationObjectiveKind.HideSpotInspection, -1,
                    _searchContext != null && _searchContext.SearchOriginRegionId.IsValid
                        ? _searchContext.SearchOriginRegionId.Value : -1,
                    -1, candidate.StableId));
                return true;
            }

            return false;
        }

        private void EnterFlashlightClueSearch(StalkerFlashlightObservation clue)
        {
            ResetChaseDestinationTracking();
            ResetNavigationRecoveryBudget();
            _hearingMemory.ClearNoiseInvestigation();
            ClearSearchRuntimeContext();
            currentState = StalkerState.SEARCH;
            searchElapsedTime = 0f;
            Vector3 direction = clue.BeamDirection.sqrMagnitude > 0f
                ? clue.BeamDirection : clue.CluePosition - transform.position;
            EnsureSearchContext(StalkerSearchSource.FlashlightClue,
                clue.CluePosition, direction);
            if (!TrySetSearchOriginDestination(clue.CluePosition))
            {
                TryPlanNextSearchCandidate();
            }
        }

        private bool IsVehicleNoiseInvestigation =>
            _hearingMemory.HasActiveNoiseInvestigation
            && _hasActiveHeardNoiseType
            && _activeHeardNoiseType == RuntimeNoiseType.VEHICLE_PUSH;

        private IReadOnlyList<HearingObservation>
            GetSelectableHearingObservations(bool suppressVehicle)
        {
            if (_currentHearingObservations == null || !suppressVehicle)
            {
                return _currentHearingObservations;
            }

            _filteredHearingObservations.Clear();

            for (int i = 0; i < _currentHearingObservations.Count; i++)
            {
                var observation = _currentHearingObservations[i];
                if (observation.NoiseType == RuntimeNoiseType.VEHICLE_PUSH)
                {
                    continue;
                }

                _filteredHearingObservations.Add(observation);
            }

            return _filteredHearingObservations;
        }

        private void TryBeginHeardNoiseSearchFromCurrentFrame()
        {
            var canBeginHearingSearch =
                currentState == StalkerState.PATROL
                || (currentState == StalkerState.SEARCH
                    && _searchContext != null
                    && _searchContext.Source
                        != StalkerSearchSource.HeardNoise);

            bool suppressVehicle =
                _currentSimulationSeconds < _vehicleNoiseIgnoreUntilSeconds;
            var observations =
                GetSelectableHearingObservations(suppressVehicle);

            if (!canBeginHearingSearch
                || _worldInteractionDriver.HasActiveInteraction
                || observations == null
                || observations.Count == 0
                || _currentHearingEvaluationTimeUtc == default
                || _currentHearingEvaluationTimeUtc.Kind
                    != System.DateTimeKind.Utc)
            {
                return;
            }

            if (!_hearingSelector.TrySelectInitial(
                    observations,
                    _currentHearingEvaluationTimeUtc,
                    out var selection)
                || !selection.HasObservation)
            {
                return;
            }

            EnterHeardNoiseSearch(
                selection.Observation);
        }

        private void TryUpdateHeardNoiseSearchFromCurrentFrame()
        {
            if (currentState != StalkerState.SEARCH
                || _searchContext == null
                || _searchContext.Source
                    != StalkerSearchSource.HeardNoise
                || !_hearingMemory.HasActiveNoiseInvestigation
                || _currentHearingEvaluationTimeUtc == default
                || _currentHearingEvaluationTimeUtc.Kind
                    != System.DateTimeKind.Utc)
            {
                return;
            }

            bool suppressVehicle =
                _vehicleInvestigationLocked
                || _currentSimulationSeconds < _vehicleNoiseIgnoreUntilSeconds;
            var observations =
                GetSelectableHearingObservations(suppressVehicle);

            if (observations == null || observations.Count == 0)
            {
                return;
            }

            if (!_hearingSelector.TrySelectInvestigationUpdate(
                    _hearingMemory,
                    observations,
                    _currentHearingEvaluationTimeUtc,
                    out var selection)
                || !selection.HasObservation)
            {
                return;
            }

            var previousPosition =
                _hearingMemory.InvestigationPosition;

            _hearingMemory.UpdateNoiseInvestigation(
                selection.Observation);

            _activeHeardNoiseType = selection.Observation.NoiseType;
            _hasActiveHeardNoiseType = true;

            if (_activeHeardNoiseType != RuntimeNoiseType.VEHICLE_PUSH)
            {
                _vehicleInvestigationLocked = false;
            }

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHearing,
                $"[STK_HEARING][UPDATE_SEARCH] " +
                $"reason={selection.Reason} " +
                $"event={selection.Observation.NoiseEventId} " +
                $"position={selection.Observation.ObservedNoisePosition} " +
                $"effectiveIntensity={selection.Observation.EffectiveIntensity:F3}");

            var updatedPosition =
                _hearingMemory.InvestigationPosition;

            //
            // Do not manufacture visual player knowledge.
            // Only the hearing hypothesis and its navigation objective move.
            //
            if ((updatedPosition - previousPosition)
                    .sqrMagnitude
                <= 0.0001f)
            {
                return;
            }

            RestartHeardNoiseSearchAt(
                updatedPosition);
        }

        private void RestartHeardNoiseSearchAt(
            Vector3 noisePosition)
        {
            var direction =
                noisePosition - transform.position;

            if (direction.sqrMagnitude <= 0.0001f)
            {
                direction =
                    transform.forward;
            }

            //
            // New hearing evidence changes the hypothesis,
            // therefore rebuild the SEARCH episode around
            // the new authoritative position.
            //
            ClearSearchRuntimeContext();

            searchElapsedTime = 0f;

            EnsureSearchContext(
                StalkerSearchSource.HeardNoise,
                noisePosition,
                direction);

            if (!TrySetHeardNoiseOriginDestination(
                    noisePosition))
            {
                TryPlanNextSearchCandidate();
            }
        }

        private void EnterHeardNoiseSearch(
            HearingObservation observation)
        {
            var noisePosition =
                observation.ObservedNoisePosition;

            var direction =
                noisePosition - transform.position;

            if (direction.sqrMagnitude <= 0.0001f)
            {
                direction =
                    transform.forward;
            }

            ResetChaseDestinationTracking();
            ResetNavigationRecoveryBudget();

            //
            // Hearing knowledge remains completely separate from
            // StalkerMemory visual player knowledge.
            //
            _hearingMemory.BeginNoiseInvestigation(
                observation);

            _activeHeardNoiseType = observation.NoiseType;
            _hasActiveHeardNoiseType = true;
            _vehicleInvestigationLocked = false;

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHearing,
                $"[STK_HEARING][ENTER_SEARCH] " +
                $"event={observation.NoiseEventId} " +
                $"type={observation.NoiseType} " +
                $"position={observation.ObservedNoisePosition} " +
                $"effectiveIntensity={observation.EffectiveIntensity:F3}");

            //
            // Start a fresh SEARCH episode without modifying
            // lastKnownPosition or manufacturing a PlayerId.
            //
            ClearSearchRuntimeContext();

            currentState =
                StalkerState.SEARCH;

            searchElapsedTime = 0f;

            EnsureSearchContext(
                StalkerSearchSource.HeardNoise,
                noisePosition,
                direction);

            if (!TrySetHeardNoiseOriginDestination(
                    noisePosition))
            {
                TryPlanNextSearchCandidate();
            }
        }

        private void EnterSearch()
        {
            var pressuredPlayer =
                _memory.CurrentTargetId;

            if (pressuredPlayer.IsValid
                && IsPlayerPressureBlocked(
                    pressuredPlayer,
                    GetCurrentSimulationTime()))
            {
                DisengagePressuredPlayer(
                    pressuredPlayer,
                    "search");

                return;
            }

            if (pressuredPlayer.IsValid)
            {
                RememberDetectionDecay(
                    pressuredPlayer,
                    GetDetectionMeterFull());
            }

            ResetChaseDestinationTracking();
            ResetNavigationRecoveryBudget();
            if (HasTypedTargetFrame && !_memory.HasLastKnownPosition)
            {
                InvalidateCurrentTarget();
                return;
            }

            currentState = StalkerState.SEARCH;
            searchElapsedTime = 0f;

            EnsureSearchContext();

            ResetSearchPointHoldRuntime();

            if (_searchContext != null
                && _searchContext.Source
                    == StalkerSearchSource.VisualTargetLoss)
            {
                ResetSearchLkpSniffRuntime();
            }

            if (HasTypedTargetFrame)
            {
                if (!TrySetSearchOriginDestination(_memory.LastKnownPosition))
                {
                    TryPlanNextSearchCandidate();
                }

                return;
            }

            if (!TrySetSearchOriginDestination(lastKnownPosition))
            {
                TryPlanNextSearchCandidate();
            }
        }

        private void TickSearch()
        {
            if (_searchContext != null
                && _searchContext.Source == StalkerSearchSource.HeardNoise)
            {
                TickHeardNoiseSearch();
                return;
            }

            if (_searchContext != null
                && _searchContext.Source == StalkerSearchSource.FlashlightClue)
            {
                TickFlashlightClueSearch();
                return;
            }

            if (HasTypedTargetFrame)
            {
                TickSearchTyped();
                return;
            }

            if (currentTarget == null)
            {
                CommitSearchEnded(
                    StalkerSearchTerminalOutcome
                        .CURRENT_TARGET_INVALID_NO_REPLACEMENT);

                ClearSearchContext();
                currentState = StalkerState.PATROL;
                StopAgentPath();
                SetCurrentPatrolDestination();
                return;
            }

            if (TryGetVisibleCurrentTargetObservation(
                    out var observedPosition))
            {
                detectionTarget = currentTarget;
                currentTarget = null;
                detectionMeter = 0f;

                CommitSearchEnded(
                    StalkerSearchTerminalOutcome
                        .SAME_TARGET_REACQUIRED);

                ClearSearchRuntimeContext();

                _detectMinimumHoldRemaining =
                    searchReacquireDetectHoldSeconds;

                if (PurgeTier == 0 || (UseFloodedPurgePatrol && _purgeHunting)) PromoteDetectionTargetToCurrentTarget(observedPosition);
                else EnterDetectState();
                return;
            }

            //
            // Real visual reacquisition above always wins.
            // Only sniff if the target is still not visible.
            //
            if (TickSearchLkpSniff())
            {
                return;
            }

            if (TickSearchPointHold())
            {
                return;
            }

            searchElapsedTime +=
                CurrentSimulationDeltaSeconds;

            if (searchElapsedTime < GetSearchDuration())
            {
                if (TickHidingInvestigationIfActive())
                {
                    return;
                }

                if (_navigation != null
                    && _navigation.HasActiveDestination
                    && _navigation.HasArrived())
                {
                    MarkSearchCandidateReached();
                }

                if (_navigation == null
                    || !_navigation.HasActiveDestination)
                {
                    if (TryBeginHideSpotInvestigationFromSearch())
                    {
                        return;
                    }

                    TryPlanNextSearchCandidateIfNotHolding();
                }

                return;
            }

            CommitSearchEnded(
                StalkerSearchTerminalOutcome.TIMEOUT);

            ClearSearchContext();
            currentState = StalkerState.PATROL;
            StopAgentPath();
            SetCurrentPatrolDestination();

            return;
        }

        private void TickFlashlightClueSearch()
        {
            if (TryAcquireDifferentVisibleTargetDuringSearch(PlayerId.Invalid))
            {
                return;
            }

            if (TickHidingInvestigationIfActive() || TickSearchPointHold())
            {
                return;
            }

            if (_navigationObjectiveKey.Kind == StalkerNavigationObjectiveKind.SearchOriginLkp
                && _navigation != null
                && _navigation.HasActiveDestination
                && (_navigation.GetExecutionStatus() == NavigationExecutionStatus.Moving
                    || _navigation.GetExecutionStatus() == NavigationExecutionStatus.RepathPending))
            {
                return;
            }

            searchElapsedTime += CurrentSimulationDeltaSeconds;
            if (searchElapsedTime < GetSearchDuration())
            {
                if (_navigation != null && _navigation.HasActiveDestination && _navigation.HasArrived())
                {
                    MarkSearchCandidateReached();
                }

                if (_navigation == null || !_navigation.HasActiveDestination)
                {
                    if (!TryBeginHideSpotInvestigationFromSearch())
                    {
                        TryPlanNextSearchCandidateIfNotHolding();
                    }
                }
                return;
            }

            CommitSearchEnded(StalkerSearchTerminalOutcome.TIMEOUT);
            ClearSearchContext();
            currentState = StalkerState.PATROL;
            StopAgentPath();
            SetCurrentPatrolDestination();
        }

        private void TickHeardNoiseSearch()
        {
            //
            // HeardNoise SEARCH deliberately has no CurrentTargetId.
            // A player identity only becomes known through the visual
            // perception pipeline.
            //
            if (!_hearingMemory.HasActiveNoiseInvestigation)
            {
                _vehicleInvestigationLocked = false;
                _hasActiveHeardNoiseType = false;
                ClearSearchRuntimeContext();

                currentState =
                    StalkerState.PATROL;

                StopAgentPath();
                SetCurrentPatrolDestination();
                return;
            }

            //
            // A real visible player converts the positional hearing
            // hypothesis into the normal visual DETECT pipeline.
            //
            if (TryAcquireDifferentVisibleTargetDuringSearch(
                    PlayerId.Invalid))
            {
                _vehicleInvestigationLocked = false;
                _hasActiveHeardNoiseType = false;
                _hearingMemory.ClearNoiseInvestigation();
                return;
            }

            if (IsVehicleNoiseInvestigation)
            {
                TickVehicleNoiseInvestigation();
                return;
            }

            if (TickSearchPointHold())
            {
                return;
            }

            //
            // The heard source owns SEARCH until Stalker physically reaches it.
            // Do not spend the SEARCH budget while travelling or recovering
            // navigation toward the source.
            //
            if (_navigationObjectiveKey.Kind
                    == StalkerNavigationObjectiveKind.SearchOriginLkp
                && _navigation != null
                && _navigation.HasActiveDestination
                && !_navigation.HasArrived())
            {
                return;
            }

            searchElapsedTime +=
                CurrentSimulationDeltaSeconds;

            if (searchElapsedTime < GetSearchDuration())
            {
                if (TickHidingInvestigationIfActive())
                {
                    return;
                }

                if (_navigation != null
                    && _navigation.HasActiveDestination
                    && _navigation.HasArrived())
                {
                    MarkSearchCandidateReached();
                }

                if (_navigation == null
                    || !_navigation.HasActiveDestination)
                {
                    if (TryBeginHideSpotInvestigationFromSearch())
                    {
                        return;
                    }

                    TryPlanNextSearchCandidateIfNotHolding();
                }

                return;
            }

            CommitSearchEnded(
                StalkerSearchTerminalOutcome.TIMEOUT);

            _hearingMemory.ClearNoiseInvestigation();
            ClearSearchContext();

            currentState =
                StalkerState.PATROL;

            StopAgentPath();
            SetCurrentPatrolDestination();
        }

        private void TickVehicleNoiseInvestigation()
        {
            if (!_vehicleInvestigationLocked)
            {
                bool closeEnough =
                    Vector3.Distance(
                        transform.position,
                        _hearingMemory.InvestigationPosition)
                    <= vehicleInvestigationArrivalDistance;

                bool navigationArrived =
                    _navigation != null
                    && _navigation.HasActiveDestination
                    && _navigation.HasArrived();

                if (!closeEnough && !navigationArrived)
                {
                    return;
                }

                _vehicleInvestigationLocked = true;
                searchElapsedTime = 0f;
                StopAgentPath();
            }

            searchElapsedTime += CurrentSimulationDeltaSeconds;
            if (searchElapsedTime < vehicleInvestigationSeconds)
            {
                return;
            }

            CommitSearchEnded(StalkerSearchTerminalOutcome.TIMEOUT);
            _vehicleNoiseIgnoreUntilSeconds =
                _currentSimulationSeconds
                + vehicleReinvestigationCooldownSeconds;
            _vehicleInvestigationLocked = false;
            _hasActiveHeardNoiseType = false;
            _hearingMemory.ClearNoiseInvestigation();
            ClearSearchContext();
            currentState = StalkerState.PATROL;
            searchElapsedTime = 0f;
            StopAgentPath();
            SetCurrentPatrolDestination();
        }

        private void TickSearchTyped()
        {
            var currentTargetId = _memory.CurrentTargetId;
            if (!currentTargetId.IsValid)
            {
                CommitSearchTerminalAndInvalidateCurrentTarget(StalkerSearchTerminalOutcome.CURRENT_TARGET_INVALID_NO_REPLACEMENT);
                return;
            }

            if (!TryGetUniqueTargetStatusDetail(currentTargetId, out var status))
            {
                if (TryAcquireDifferentVisibleTargetDuringSearch(currentTargetId))
                {
                    return;
                }

                CommitSearchEnded(StalkerSearchTerminalOutcome.CURRENT_TARGET_INVALID_NO_REPLACEMENT);
                ClearSearchContext();
                if (currentState == StalkerState.SEARCH)
                {
                    currentState = StalkerState.PATROL;
                    SetCurrentPatrolDestination();
                }

                return;
            }

            if (!status.IsHidden && !status.Eligibility.Eligible)
            {
                if (TryAcquireDifferentVisibleTargetDuringSearch(currentTargetId))
                {
                    return;
                }

                CommitSearchEnded(StalkerSearchTerminalOutcome.CURRENT_TARGET_INVALID_NO_REPLACEMENT);
                ClearSearchContext();
                if (currentState == StalkerState.SEARCH)
                {
                    currentState = StalkerState.PATROL;
                    SetCurrentPatrolDestination();
                }

                return;
            }

            var hasDuplicate = false;
            if (!status.IsHidden
                && TryGetUniqueVisibleTargetCandidate(currentTargetId, out var candidate, out hasDuplicate))
            {
                if (!candidate.Eligibility.Eligible)
                {
                    CommitSearchTerminalAndInvalidateCurrentTarget(StalkerSearchTerminalOutcome.CURRENT_TARGET_INVALID_NO_REPLACEMENT);
                    return;
                }

                var observation = candidate.Observation;

                CommitSearchEnded(
                    StalkerSearchTerminalOutcome
                        .SAME_TARGET_REACQUIRED);

                currentTarget = null;
                _memory.ClearCurrentTarget();

                ClearSearchRuntimeContext();

                TryBeginTypedDetection(observation);
                return;
            }

            if (hasDuplicate || !_memory.HasLastKnownPosition)
            {
                CommitSearchTerminalAndInvalidateCurrentTarget(StalkerSearchTerminalOutcome.CURRENT_TARGET_INVALID_NO_REPLACEMENT);
                return;
            }

            if (TryAcquireDifferentVisibleTargetDuringSearch(currentTargetId))
            {
                return;
            }

            //
            // All legitimate visual reacquisition opportunities above
            // have priority over the presentation sniff.
            //
            if (TickSearchLkpSniff())
            {
                return;
            }

            if (TickSearchPointHold())
            {
                return;
            }

            searchElapsedTime += CurrentSimulationDeltaSeconds;
            if (searchElapsedTime < GetSearchDuration())
            {
                if (TickHidingInvestigationIfActive())
                {
                    return;
                }

                if (_navigation != null && _navigation.HasActiveDestination && _navigation.HasArrived())
                {
                    MarkSearchCandidateReached();
                }

                if (_navigation == null || !_navigation.HasActiveDestination)
                {
                    if (TryBeginHideSpotInvestigationFromSearch())
                    {
                        return;
                    }

                    TryPlanNextSearchCandidateIfNotHolding();
                }

                return;
            }

            CommitSearchEnded(StalkerSearchTerminalOutcome.TIMEOUT);
            ClearSearchContext();
            currentState = StalkerState.PATROL;
            StopAgentPath();
            SetCurrentPatrolDestination();
        }

        private bool TryGetVisibleCurrentTargetObservation(out Vector3 observedPosition)
        {
            observedPosition = default;

            if (visionSensor == null || visionSensor.Candidate != currentTarget)
            {
                return false;
            }

            if (!visionSensor.RefreshVisibility())
            {
                return false;
            }

            observedPosition = visionSensor.LastObservedPosition;
            return true;
        }

        private double _nextFloodedChasePathAttempt;

        private static readonly Unity.Profiling.ProfilerMarker ChaseNavigationMarker =
            new Unity.Profiling.ProfilerMarker("Stalker.ChaseNavigation");

        private void SetChaseDestination(Vector3 observedPosition)
        {
            using var profile = ChaseNavigationMarker.Auto();
            if (!CanUseNavigation())
            {
                _navigation?.ClearDestinationCache();
                ResetChaseDestinationTracking();
                return;
            }

            _chaseDestinationRefreshElapsed += CurrentSimulationDeltaSeconds;

            if (_navigation.HasActiveDestination
                && _hasLastChaseRequestedDestination
                && _chaseDestinationRefreshElapsed < GetChaseDestinationRefreshInterval()
                && Vector3.Distance(
                    _lastChaseRequestedDestination,
                    observedPosition) < GetChaseDestinationRefreshDistance())
            {
                return;
            }

            // Keep failed path queries from repeating every simulation tick.
            if (UseFloodedPurgePatrol)
            {
                if (_currentSimulationSeconds < _nextFloodedChasePathAttempt) return;
                _nextFloodedChasePathAttempt = _currentSimulationSeconds + .25d;
            }

            if (!TryResolveReachableChaseDestination(
                    observedPosition,
                    out var chaseDestination))
            {
                return;
            }

            var result = UseFloodedPurgePatrol
                ? _navigation.FollowEvaluatedDestination(chaseDestination)
                : _navigation.RequestDestination(chaseDestination, NavigationRequestIntent.TrackMovingGoal);

            if (!result.IsAccepted)
            {
                return;
            }

            _lastChaseRequestedDestination = chaseDestination;
            _hasLastChaseRequestedDestination = true;
            _chaseDestinationRefreshElapsed = 0f;

            SetNavigationObjective(new StalkerNavigationObjectiveKey(
                StalkerNavigationObjectiveKind.ChaseTarget,
                -1,
                -1,
                _memory.CurrentTargetId.IsValid
                    ? _memory.CurrentTargetId.Value
                    : -1));
        }

        private void LogChaseRuntimeDiagnostic(
            string phase,
            bool visible,
            Vector3 targetSample,
            bool force = false)
        {
            if (!chaseRuntimeDiagnostics
                || !RuntimeLog.IsEnabled(
                    RuntimeLogCategory.StalkerChase))
            {
                return;
            }

            var visibilityChanged =
                !_hasChaseDiagnosticVisibilityState
                || _lastChaseDiagnosticVisible != visible;

            _hasChaseDiagnosticVisibilityState = true;
            _lastChaseDiagnosticVisible = visible;

            var now = _currentSimulationSeconds;

            if (!force
                && !visibilityChanged
                && now < _nextChaseRuntimeDiagnosticTime)
            {
                return;
            }

            _nextChaseRuntimeDiagnosticTime =
                now + Mathf.Max(
                    0.02f,
                    chaseRuntimeDiagnosticInterval);

            var agent = GetComponent<NavMeshAgent>();

            var agentUsable =
                agent != null
                && agent.enabled
                && agent.isOnNavMesh;

            var velocity =
                agent != null
                    ? agent.velocity
                    : Vector3.zero;

            var agentNextPosition =
                agentUsable
                    ? agent.nextPosition
                    : transform.position;

            var agentTransformGap =
                Vector3.Distance(
                    agentNextPosition,
                    transform.position);

            var agentUpdatePosition =
                agent != null
                && agent.updatePosition;

            var agentUpdateRotation =
                agent != null
                && agent.updateRotation;

            var desiredVelocity =
                agentUsable
                    ? agent.desiredVelocity
                    : Vector3.zero;

            var steeringTarget =
                agentUsable
                    ? agent.steeringTarget
                    : transform.position;

            var hasPath =
                agentUsable
                && agent.hasPath;

            var pathPending =
                agentUsable
                && agent.pathPending;

            var remainingDistance =
                hasPath
                    ? agent.remainingDistance
                    : -1f;

            var pathStatus =
                hasPath
                    ? agent.pathStatus.ToString()
                    : "None";

            var navDestination = default(Vector3);

            var hasNavigationDestination =
                _navigation != null
                && _navigation.TryGetActiveDestination(
                    out navDestination);

            var requestedDestination =
                _hasLastChaseRequestedDestination
                    ? _lastChaseRequestedDestination
                    : default;

            var toTarget =
                targetSample - transform.position;

            toTarget.y = 0f;

            var forward = transform.forward;
            forward.y = 0f;

            var planarDesiredVelocity =
                desiredVelocity;

            planarDesiredVelocity.y = 0f;

            var planarVelocity =
                velocity;

            planarVelocity.y = 0f;

            var facingError =
                toTarget.sqrMagnitude > 0.0001f
                && forward.sqrMagnitude > 0.0001f
                    ? Vector3.Angle(
                        forward,
                        toTarget)
                    : 0f;

            var desiredTurnAngle =
                planarDesiredVelocity.sqrMagnitude > 0.0001f
                && forward.sqrMagnitude > 0.0001f
                    ? Vector3.Angle(
                        forward,
                        planarDesiredVelocity)
                    : 0f;

            var velocityDesiredAngle =
                planarVelocity.sqrMagnitude > 0.0001f
                && planarDesiredVelocity.sqrMagnitude > 0.0001f
                    ? Vector3.Angle(
                        planarVelocity,
                        planarDesiredVelocity)
                    : 0f;

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerChase,
                $"[STK_CHASE_DIAG] " +
                $"phase={phase} " +
                $"t={now:F3} " +
                $"dt={_currentSimulationDeltaSeconds:F3} " +
                $"state={currentState} " +
                $"target={_memory.CurrentTargetId} " +
                $"visible={visible} " +
                $"grace={_chaseVisualLossElapsed:F3}/{chaseVisualLossGraceSeconds:F3} " +

                $"stalker={transform.position} " +
                $"nextPos={agentNextPosition} " +
                $"nextPosGap={agentTransformGap:F3} " +
                $"updatePosition={agentUpdatePosition} " +
                $"updateRotation={agentUpdateRotation} " +
                $"forward={transform.forward} " +
                $"targetSample={targetSample} " +
                $"lkp={lastKnownPosition} " +

                $"hasReqDest={_hasLastChaseRequestedDestination} " +
                $"reqDest={requestedDestination} " +
                $"hasNavDest={hasNavigationDestination} " +
                $"navDest={navDestination} " +
                $"steering={steeringTarget} " +

                $"velocity={velocity} " +
                $"velocitySpeed={velocity.magnitude:F3} " +
                $"desiredVelocity={desiredVelocity} " +
                $"desiredSpeed={desiredVelocity.magnitude:F3} " +

                $"facingError={facingError:F1} " +
                $"desiredTurn={desiredTurnAngle:F1} " +
                $"velocityDesiredAngle={velocityDesiredAngle:F1} " +

                $"pathPending={pathPending} " +
                $"hasPath={hasPath} " +
                $"pathStatus={pathStatus} " +
                $"remaining={remainingDistance:F3} " +

                $"agentSpeed={(agent != null ? agent.speed : -1f):F2} " +
                $"accel={(agent != null ? agent.acceleration : -1f):F2} " +
                $"angular={(agent != null ? agent.angularSpeed : -1f):F1} " +

                $"refreshElapsed={_chaseDestinationRefreshElapsed:F3} " +
                $"refreshInterval={chaseDestinationRefreshInterval:F3} " +
                $"refreshDistance={chaseDestinationRefreshDistance:F3} " +
                $"predictionLead={chasePredictionLeadSeconds:F3} " +
                $"predictionMax={chasePredictionMaxDistance:F3}");
        }

        private Vector3 GetPredictedChaseDestination(
            Vector3 observedPosition)
        {
            var nowSeconds = CurrentSimulationTimeSeconds;

            if (!_hasPreviousChaseObservation)
            {
                _hasPreviousChaseObservation = true;
                _previousChaseObservedPosition = observedPosition;
                _previousChaseObservationTimeSeconds = nowSeconds;
                return observedPosition;
            }

            var deltaSeconds =
                nowSeconds - _previousChaseObservationTimeSeconds;

            var previousPosition =
                _previousChaseObservedPosition;

            _previousChaseObservedPosition = observedPosition;
            _previousChaseObservationTimeSeconds = nowSeconds;

            if (deltaSeconds <= 0.0001f)
            {
                return observedPosition;
            }

            var displacement =
                observedPosition - previousPosition;

            displacement.y = 0f;

            var velocity =
                displacement / deltaSeconds;

            var leadOffset =
                velocity * Mathf.Max(
                    0f,
                    chasePredictionLeadSeconds);

            var maxLeadDistance =
                Mathf.Max(
                    0f,
                    chasePredictionMaxDistance);

            if (leadOffset.sqrMagnitude
                > maxLeadDistance * maxLeadDistance)
            {
                leadOffset =
                    leadOffset.normalized * maxLeadDistance;
            }

            return observedPosition + leadOffset;
        }

        private bool TryResolveReachableChaseDestination(
            Vector3 observedPosition,
            out Vector3 destination)
        {
            var predictedDestination =
                GetPredictedChaseDestination(
                    observedPosition);

            if (_navigation.EvaluateDestination(
                    predictedDestination).IsComplete)
            {
                destination = predictedDestination;
                return true;
            }

            var agent = GetComponent<NavMeshAgent>();
            if (agent != null
                && agent.enabled
                && agent.isOnNavMesh)
            {
                var projectionRadius =
                    Mathf.Max(
                        0.01f,
                        chasePredictionMaxDistance);

                if (NavMesh.SamplePosition(
                        predictedDestination,
                        out var hit,
                        projectionRadius,
                        agent.areaMask)
                    && _navigation.EvaluateDestination(
                        hit.position).IsComplete)
                {
                    destination = hit.position;
                    return true;
                }
            }

            if (_navigation.EvaluateDestination(
                    observedPosition).IsComplete)
            {
                destination = observedPosition;
                return true;
            }

            destination = observedPosition;
            return false;
        }

        private void EnsureSearchContext()
        {
            if (_searchContext != null)
            {
                return;
            }

            var origin =
                _memory.HasLastKnownPosition
                    ? _memory.LastKnownPosition
                    : lastKnownPosition;

            var direction =
                _memory.HasLastSeenDirection
                    ? _memory.LastSeenDirection
                    : transform.forward;

            EnsureSearchContext(
                StalkerSearchSource.VisualTargetLoss,
                origin,
                direction);
        }

        private void EnsureSearchContext(
            StalkerSearchSource source,
            Vector3 origin,
            Vector3 direction)
        {
            if (_searchContext != null)
            {
                return;
            }

            var originRegionId =
                RegionId.Invalid;

            if (EnsureStalkerSpatialRuntimeInitialized()
                && TryResolveNearestSpatialNode(
                    origin,
                    out var originNodeId)
                && _regionGraph != null)
            {
                _regionGraph.TryGetRegionForNode(
                    originNodeId,
                    out originRegionId);
            }

            var startTime =
                new AiSimulationTime(
                    _legacySimulationTick < 0
                        ? 0
                        : _legacySimulationTick,
                    System.Math.Max(
                        0d,
                        _currentSimulationSeconds));

            _searchEpisodeSequence++;

            _searchContext =
                new StalkerSearchContext(
                    new SearchEpisodeId(
                        _searchEpisodeSequence),
                    source,
                    origin,
                    direction,
                    startTime,
                    originRegionId);


            _searchCandidatePlanningExhausted =
                false;
        }

        private void MarkSearchCandidateReached()
        {
            if (_searchContext == null || searchCandidateNodeId < 0)
            {
                _navigation?.Stop();
                return;
            }

            _searchContext.RecordPhysicalCandidateArrival(searchCandidateNodeId);
            _coverageMemory?.RecordPhysicalNodeArrival(searchCandidateNodeId, CurrentSimulationTimeSeconds);
            searchCandidateNodeId = -1;
            _blackboard.DestinationSpatialNodeId = -1;
            _searchCandidatePlanningExhausted = false;
            _navigation?.Stop();
        }

        private bool TryPlanNextSearchCandidateIfNotHolding()
        {
            return !_searchCandidatePlanningExhausted && TryPlanNextSearchCandidate();
        }

        private bool TryBeginHideSpotInvestigationFromSearch(
            ulong preferredHideSpotId = 0UL)
        {
            InitializeHidingInvestigation();
            if (_hidingInvestigation == null
                || _hidingInvestigation.HasActiveCandidate
                || _searchContext == null)
            {
                return false;
            }

            if (_hideSpotAdapter.CollectCandidates(_hideSpotCandidates) <= 0)
            {
                return false;
            }

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][CANDIDATES] " +
                $"count={_hideSpotCandidates.Count} " +
                $"origin={_searchContext.SearchOriginPosition} " +
                $"radius={hideSpotSearchRadius:F2} " +
                $"stalker={transform.position}",
                this);

            StalkerHideSpotCandidate selectedCandidate = default;

            if (preferredHideSpotId != 0UL)
            {
                for (int i = 0; i < _hideSpotCandidates.Count; i++)
                {
                    var candidate = _hideSpotCandidates[i];

                    if (candidate.IsValid
                        && candidate.StableId == preferredHideSpotId)
                    {
                        selectedCandidate = candidate;
                        break;
                    }
                }

                if (!selectedCandidate.IsValid)
                {
                    return false;
                }
            }
            else
            {
                var selectorConfig =
                    GetHideSpotSelectorConfig();

                if (!_hideSpotSelector.TrySelectV02(
                        _searchContext.SearchOriginPosition,
                        _hideSpotCandidates,
                        _hideSpotMemory,
                        CurrentSimulationTimeSeconds,
                        selectorConfig,
                        V02KnownHideTier,
                        out var selection))
                {
                    RuntimeLog.Log(
                        RuntimeLogCategory.StalkerHideFlow,
                        $"[STK_HIDE_FLOW][NO_HIDE_SPOT_SELECTED] " +
                        $"count={_hideSpotCandidates.Count} " +
                        $"origin={_searchContext.SearchOriginPosition} " +
                        $"stalker={transform.position}",
                        this);

                    return false;
                }

                selectedCandidate =
                    selection.Candidate;
            }

            if (!_hideSpotMemory.CanInspect(selectedCandidate.StableId, CurrentSimulationTimeSeconds)) return false;

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][SELECTED] " +
                $"stableId={selectedCandidate.StableId} " +
                $"inspect={selectedCandidate.InspectPosition} " +
                $"origin={_searchContext.SearchOriginPosition} " +
                $"stalker={transform.position}",
                this);

            var inspectNavigationStatus =
                TryRequestSearchDestination(
                    selectedCandidate.InspectPosition);

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][NAV_REQUEST] " +
                $"stableId={selectedCandidate.StableId} " +
                $"inspect={selectedCandidate.InspectPosition} " +
                $"status={inspectNavigationStatus} " +
                $"pathStatus={_navigation?.GetPathStatus()} " +
                $"execution={_navigation?.GetExecutionStatus()} " +
                $"failure={_navigation?.CurrentFailureReason} " +
                $"stalker={transform.position}",
                this);

            if (inspectNavigationStatus
                != NavigationEvaluationStatus.Complete)
            {
                RuntimeLog.Log(
                    RuntimeLogCategory.StalkerHideFlow,
                    $"[STK_HIDE_FLOW][NAV_REJECT] " +
                    $"stableId={selectedCandidate.StableId} " +
                    $"inspect={selectedCandidate.InspectPosition} " +
                    $"status={inspectNavigationStatus}",
                    this);

                return false;
            }

            _hidingInvestigation.Begin(selectedCandidate);

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][INVESTIGATION_BEGIN] " +
                $"stableId={selectedCandidate.StableId} " +
                $"inspect={selectedCandidate.InspectPosition}",
                this);

            _hideSpotInspectionLogged = false;
            searchCandidateNodeId = -1;
            _blackboard.DestinationSpatialNodeId = -1;
            _searchCandidatePlanningExhausted = false;
            SetNavigationObjective(new StalkerNavigationObjectiveKey(
                StalkerNavigationObjectiveKind.HideSpotInspection,
                -1,
                _searchContext.SearchOriginRegionId.IsValid
                    ? _searchContext.SearchOriginRegionId.Value
                    : -1,
                _memory.CurrentTargetId.IsValid
                    ? _memory.CurrentTargetId.Value
                    : -1,
                selectedCandidate.StableId));
            return true;
        }

        private bool TickHidingInvestigationIfActive()
        {
            if (_hidingInvestigation == null
                || !_hidingInvestigation.HasActiveCandidate)
            {
                return false;
            }

            var activeCandidate = _hidingInvestigation.ActiveCandidate;
            var inspectDistance = Mathf.Max(0f, hideSpotInspectDistance);
            var deltaToInspectPoint =
                transform.position - activeCandidate.InspectPosition;
            var withinInspectRange =
                deltaToInspectPoint.sqrMagnitude
                <= inspectDistance * inspectDistance;

            if (!withinInspectRange
                && (_navigation == null
                    || !_navigation.HasActiveDestination))
            {
                RuntimeLog.Log(
                    RuntimeLogCategory.StalkerHideFlow,
                    $"[STK_HIDE_FLOW][INVESTIGATION_RESET_NO_DEST] " +
                    $"stableId={activeCandidate.StableId} " +
                    $"inspect={activeCandidate.InspectPosition} " +
                    $"stalker={transform.position} " +
                    $"distance={Vector3.Distance(transform.position, activeCandidate.InspectPosition):F2}",
                    this);

                _hidingInvestigation.Reset();
                _hideSpotInspectionLogged = false;
                ClearNavigationObjective();
                _searchCandidatePlanningExhausted = false;
                return false;
            }

            var result = _hidingInvestigation.Tick(
                transform.position,
                CurrentSimulationDeltaSeconds,
                GetCurrentSimulationTime(),
                GetHideSpotInspectionConfig());

            switch (result.Status)
            {
                case StalkerHidingInvestigationTickStatus.MovingToSpot:
                    RuntimeLog.Log(
                        RuntimeLogCategory.StalkerHideFlow,
                        $"[STK_HIDE_FLOW][MOVING_TO_SPOT] " +
                        $"stableId={activeCandidate.StableId} " +
                        $"inspect={activeCandidate.InspectPosition} " +
                        $"stalker={transform.position} " +
                        $"hasDestination={_navigation?.HasActiveDestination}",
                        this);

                    return true;
                case StalkerHidingInvestigationTickStatus.Inspecting:
                    if (!_hideSpotInspectionLogged)
                    {
                        RuntimeLog.Log(
                            RuntimeLogCategory.StalkerHideFlow,
                            $"[STK_HIDE_FLOW][INSPECTING] " +
                            $"stableId={activeCandidate.StableId} " +
                            $"inspect={activeCandidate.InspectPosition} " +
                            $"stalker={transform.position}",
                            this);

                        _hideSpotInspectionLogged = true;
                    }

                    return true;
                case StalkerHidingInvestigationTickStatus.Empty:
                    RuntimeLog.Log(
                        RuntimeLogCategory.StalkerHideFlow,
                        $"[STK_HIDE_FLOW][EMPTY] " +
                        $"stableId={activeCandidate.StableId}",
                        this);

                    _navigation?.Stop();
                    ClearNavigationObjective();
                    _searchCandidatePlanningExhausted = false;
                    _hideSpotInspectionLogged = false;
                    return false;
                case StalkerHidingInvestigationTickStatus.Occupied:
                    RuntimeLog.Log(
                        RuntimeLogCategory.StalkerHideFlow,
                        $"[STK_HIDE_FLOW][OCCUPIED] " +
                        $"stableId={activeCandidate.StableId} " +
                        $"player={result.InspectionResult.ConfirmedPlayerId}",
                        this);

                    HandleOccupiedHideSpotInspection(result);
                    _hideSpotInspectionLogged = false;
                    return true;
                case StalkerHidingInvestigationTickStatus.Protected:
                    _navigation?.Stop();
                    ClearNavigationObjective();
                    _searchCandidatePlanningExhausted = true;
                    _hideSpotInspectionLogged = false;
                    return false;
                case StalkerHidingInvestigationTickStatus.Invalid:
                    RuntimeLog.Log(
                        RuntimeLogCategory.StalkerHideFlow,
                        $"[STK_HIDE_FLOW][INVALID] " +
                        $"stableId={activeCandidate.StableId}",
                        this);

                    _navigation?.Stop();
                    ClearNavigationObjective();
                    _searchCandidatePlanningExhausted = false;
                    _hideSpotInspectionLogged = false;
                    return false;
                default:
                    return false;
            }
        }

        private void HandleOccupiedHideSpotInspection(
            StalkerHidingInvestigationTickResult result)
        {
            var inspection = result.InspectionResult;
            if (inspection.Occupied && inspection.ConfirmedPlayerId.IsValid)
                RecordV02SeenHideEntry(result.Candidate.StableId, inspection.ConfirmedPlayerId);
            if (!inspection.Occupied
                || !inspection.ConfirmedPlayerId.IsValid)
            {
                return;
            }

            if (!inspection.ConfirmedEligibility.Eligible)
            {
                _navigation?.Stop();
                ClearNavigationObjective();
                _searchCandidatePlanningExhausted = false;
                return;
            }

            var pressure =
                AddPlayerPressure(
                    inspection.ConfirmedPlayerId,
                    playerPressureHideRevealGain,
                    "hide-reveal");

            if (pressure >= playerPressureStopThreshold)
            {
                CommitSearchEnded(
                    StalkerSearchTerminalOutcome
                        .CURRENT_TARGET_INVALID_NO_REPLACEMENT);

                DisengagePressuredPlayer(
                    inspection.ConfirmedPlayerId,
                    "hide-reveal");

                return;
            }

            var observedAt = GetCurrentSimulationTime();
            var distance = Vector3.Distance(
                transform.position,
                inspection.ConfirmedPosition);

            var observation = new VisionObservation(
                inspection.ConfirmedPlayerId,
                inspection.ConfirmedPosition,
                inspection.ConfirmedDirection,
                observedAt,
                distance);

            _memory.SetCurrentTarget(observation.PlayerId);
            _memory.TryAcceptCurrentTargetObservation(observation);
            _memory.ClearDetectionTarget();
            currentTarget = null;
            detectionTarget = null;
            detectionMeter = 0f;
            lastKnownPosition = observation.ObservedPosition;

            CommitSearchEnded(
                StalkerSearchTerminalOutcome.NEW_ELIGIBLE_TARGET_OBSERVED);
            ClearSearchRuntimeContext();
            ResetChaseDestinationTracking();
            ResetNavigationRecoveryBudget();

            _detectMinimumHoldRemaining = 0f;
            if (PurgeTier == 0) currentState = StalkerState.CHASE;
            else EnterDetectState();

            _hideSpotRevealGraceActive = true;
            _hideSpotRevealGraceElapsed = 0f;
            _hideSpotRevealPlayerId =
                observation.PlayerId;
            _v02HideRevealCaptured = V02TargetTiers != null;
            if (_v02HideRevealCaptured)
            {
                int tier = V02TargetTiers.TryGetValue(observation.PlayerId, out int observedTier) ? observedTier : -1;
                _v02HideRevealTrack = (float)EchoProtocol.AI.Common.AED.AEDV02PilotPolicy.RevealTrackSeconds(tier);
                _v02HideRevealGrace = (float)EchoProtocol.AI.Common.AED.AEDV02PilotPolicy.RevealGraceSeconds(tier);
            }

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][FORCED_DETECT_START] " +
                $"player={observation.PlayerId} " +
                $"grace={AppliedHideRevealGraceSeconds:F2} " +
                $"track={AppliedHideRevealTrackSeconds:F2}",
                this);

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][GRACE_START] " +
                $"player={observation.PlayerId} " +
                $"duration={AppliedHideRevealGraceSeconds:F2} " +
                $"stalker={transform.position}",
                this);
        }

        private StalkerHideSpotSelectorConfig GetHideSpotSelectorConfig()
        {
            return new StalkerHideSpotSelectorConfig(
                hideSpotSearchRadius,
                hideSpotConfirmedUseBias,
                hideSpotEmptyInspectionPenalty,
                RemoteFixedBalanceSnapshot.GameplayValue("hideReinspectCooldown", hideSpotReinspectCooldown),
                TargetSelectionTieEpsilon);
        }

        private StalkerHideSpotInspectionConfig GetHideSpotInspectionConfig()
        {
            return new StalkerHideSpotInspectionConfig(
                hideSpotInspectDistance,
                RemoteFixedBalanceSnapshot.GameplayValue("hideInspectSeconds", hideSpotInspectDuration));
        }

        private AiSimulationTime GetCurrentSimulationTime()
        {
            return _currentSimulationStep.Time.IsValid
                ? _currentSimulationStep.Time
                : new AiSimulationTime(
                    _legacySimulationTick < 0 ? 0 : _legacySimulationTick,
                    System.Math.Max(0d, _currentSimulationSeconds));
        }

        private float AddPlayerPressure(
            PlayerId playerId,
            float amount,
            string source)
        {
            if (!playerId.IsValid)
            {
                return 0f;
            }

            var pressure =
                _targetHistoryMemory.AddPressure01(
                    playerId,
                    GetCurrentSimulationTime(),
                    Mathf.Max(0f, amount),
                    Mathf.Max(
                        1f,
                        playerPressureDecayWindowSeconds));

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_PLAYER_PRESSURE] " +
                $"player={playerId} " +
                $"source={source} " +
                $"pressure={pressure:F2}/" +
                $"{playerPressureStopThreshold:F2}",
                this);

            return pressure;
        }

        private bool IsPlayerPressureBlocked(
            PlayerId playerId,
            AiSimulationTime now)
        {
            if (!playerId.IsValid)
            {
                return false;
            }

            return _targetHistoryMemory.GetPressure01(
                    playerId,
                    now,
                    Mathf.Max(
                        1f,
                        playerPressureDecayWindowSeconds))
                >= playerPressureStopThreshold;
        }

        private void DisengagePressuredPlayer(
            PlayerId playerId,
            string source)
        {
            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_PLAYER_PRESSURE][RELIEF] " +
                $"player={playerId} " +
                $"source={source}",
                this);

            ClearDetectionContext();
            ClearTargetContext();
            ClearSearchRuntimeContext();

            ResetHideSpotRevealGrace();
            ResetChaseDestinationTracking();
            ResetNavigationRecoveryBudget();

            _navigation?.Stop();

            currentState =
                StalkerState.PATROL;

            SetCurrentPatrolDestination();
        }

        private bool TryPlanNextSearchCandidate()
        {
            EnsureSearchContext();
            if (_searchContext == null)
            {
                return false;
            }

            if (_searchPlanner == null)
            {
                EnsureStalkerSpatialRuntimeInitialized();
            }

            if (_searchPlanner == null || !TryResolveNearestSpatialNode(transform.position, out var currentNodeId))
            {
                _navigation?.Stop();
                _searchCandidatePlanningExhausted = true;
                return false;
            }

            var maxAttempts = _spatialPatrolGraph?.Nodes?.Count ?? 0;
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                if (!_searchPlanner.TrySelectCandidate(
                        _searchContext,
                        searchRadius,
                        currentNodeId,
                        _blackboard.PreviousSpatialNodeId,
                        out var selection))
                {
                    _navigation?.Stop();
                    _searchCandidatePlanningExhausted = true;
                    return false;
                }

                var destinationStatus = TryRequestSearchDestination(selection.DestinationNode.Position);
                if (destinationStatus == NavigationEvaluationStatus.Complete)
                {
                    _searchContext.RecordCandidateAttempt(selection.DestinationNode.Id);
                    searchCandidateNodeId = selection.DestinationNode.Id;
                    _blackboard.DestinationSpatialNodeId = selection.DestinationNode.Id;
                    _searchCandidatePlanningExhausted = false;
                    SetNavigationObjective(new StalkerNavigationObjectiveKey(
                        StalkerNavigationObjectiveKind.SearchCandidate,
                        selection.DestinationNode.Id,
                        -1,
                        _memory.CurrentTargetId.IsValid ? _memory.CurrentTargetId.Value : -1));
                    return true;
                }

                if (!IsSearchCandidateSpecificDestinationFailure(destinationStatus))
                {
                    _navigation?.Stop();
                    return false;
                }

                _searchContext.RecordCandidateAttempt(selection.DestinationNode.Id);
            }

            _navigation?.Stop();
            _searchCandidatePlanningExhausted = true;
            return false;
        }

        private void CommitSearchEnded(StalkerSearchTerminalOutcome outcome)
        {
            if (_searchContext == null
                || !_searchContext.EpisodeId.IsValid
                || _lastCommittedSearchEpisodeId == _searchContext.EpisodeId)
            {
                return;
            }

            _lastCommittedSearchEndedFact = new StalkerSearchEndedFact(
                _searchContext.EpisodeId,
                outcome,
                _currentSimulationStep.Time.IsValid
                    ? _currentSimulationStep.Time
                    : new AiSimulationTime(_legacySimulationTick < 0 ? 0 : _legacySimulationTick, System.Math.Max(0d, _currentSimulationSeconds)));
            _lastCommittedSearchEpisodeId = _searchContext.EpisodeId;
        }

        private void CommitSearchTerminalAndInvalidateCurrentTarget(StalkerSearchTerminalOutcome outcome)
        {
            CommitSearchEnded(outcome);
            ClearSearchRuntimeContext();
            InvalidateCurrentTarget();
        }

        private void CommitSearchTerminalAndInvalidateDetectionTarget(StalkerSearchTerminalOutcome outcome)
        {
            CommitSearchEnded(outcome);
            ClearSearchRuntimeContext();
            InvalidateDetectionTarget();
        }

        private bool TryAcquireDifferentVisibleTargetDuringSearch(
            PlayerId currentTargetId)
        {
            if (_currentVisibleTargetCandidates == null)
            {
                return false;
            }

            var simulationTime = GetCurrentSimulationTime();

            StalkerTargetPolicySignalBuilder.Build(
                _currentVisibleTargetCandidates,
                _currentVisibleObjectiveCarrierIds,
                simulationTime,
                _targetHistoryMemory,
                _targetPolicyCandidates);

            _searchTargetPolicyCandidates.Clear();

            for (var i = 0;
                i < _targetPolicyCandidates.Count;
                i++)
            {
                var candidate =
                    _targetPolicyCandidates[i];

                if ((currentTargetId.IsValid
                        && candidate.PlayerId == currentTargetId)
                    || IsPlayerPressureBlocked(
                        candidate.PlayerId,
                        simulationTime))
                {
                    continue;
                }

                _searchTargetPolicyCandidates.Add(
                    candidate);
            }

            if (!AdaptiveStalkerTargetPolicy.TrySelectV02Target(
                    _searchTargetPolicyCandidates,
                    V02TargetTiers,
                    out var selectedObservation))
            {
                return false;
            }

            CommitSearchEnded(
                StalkerSearchTerminalOutcome
                    .NEW_ELIGIBLE_TARGET_OBSERVED);

            currentTarget = null;
            _memory.ClearCurrentTarget();

            ClearSearchRuntimeContext();

            TryBeginTypedDetection(
                selectedObservation);
            return true;
        }

        private bool TrySetSearchDestination(Vector3 rememberedPosition)
        {
            return TryRequestSearchDestination(rememberedPosition) == NavigationEvaluationStatus.Complete;
        }

        private NavigationEvaluationStatus TryRequestSearchDestination(Vector3 rememberedPosition)
        {
            if (!CanUseNavigation())
            {
                _navigation?.ClearDestinationCache();
                return _navigation == null
                    ? NavigationEvaluationStatus.AgentUnavailable
                    : NavigationEvaluationStatus.AgentNotOnNavMesh;
            }

            var evaluation = _navigation.EvaluateDestination(rememberedPosition);
            if (!evaluation.IsComplete)
            {
                return evaluation.Status;
            }

            return ToSearchDestinationRequestStatus(_navigation.RequestDestination(
                rememberedPosition,
                NavigationRequestIntent.NewGoal));
        }

        private static NavigationEvaluationStatus ToSearchDestinationRequestStatus(NavigationPlanResult result)
        {
            switch (result.Status)
            {
                case NavigationPlanStatus.Accepted:
                case NavigationPlanStatus.AlreadyActive:
                    return NavigationEvaluationStatus.Complete;
                case NavigationPlanStatus.AgentUnavailable:
                    return NavigationEvaluationStatus.AgentUnavailable;
                case NavigationPlanStatus.AgentNotOnNavMesh:
                    return NavigationEvaluationStatus.AgentNotOnNavMesh;
                case NavigationPlanStatus.DestinationRequestFailed:
                    return NavigationEvaluationStatus.DestinationInvalid;
                default:
                    return NavigationEvaluationStatus.Invalid;
            }
        }

        private bool TrySetSearchOriginDestination(Vector3 rememberedPosition)
        {
            if (!TrySetSearchDestination(rememberedPosition))
            {
                return false;
            }

            searchCandidateNodeId = -1;
            _blackboard.DestinationSpatialNodeId = -1;
            SetNavigationObjective(new StalkerNavigationObjectiveKey(
                StalkerNavigationObjectiveKind.SearchOriginLkp,
                -1,
                _searchContext != null && _searchContext.SearchOriginRegionId.IsValid
                    ? _searchContext.SearchOriginRegionId.Value
                    : -1,
                _memory.CurrentTargetId.IsValid ? _memory.CurrentTargetId.Value : -1));
            return true;
        }

        private bool TrySetHeardNoiseOriginDestination(
            Vector3 noisePosition)
        {
            //
            // Prefer the exact noise position when it is already
            // a complete reachable NavMesh destination.
            //
            if (TrySetSearchOriginDestination(
                    noisePosition))
            {
                return true;
            }

            //
            // Noise Maker is floor-snapped by Physics, not NavMesh.
            // Resolve the nearest reachable NavMesh point instead of
            // abandoning the heard source and starting a generic search.
            //
            var agent =
                GetComponent<NavMeshAgent>();

            if (agent == null
                || !agent.enabled
                || !agent.isOnNavMesh)
            {
                return false;
            }

            const float sampleRadius = 1.5f;

            if (!NavMesh.SamplePosition(
                    noisePosition,
                    out var hit,
                    sampleRadius,
                    agent.areaMask))
            {
                return false;
            }

            return TrySetSearchOriginDestination(
                hit.position);
        }

        private bool IsWithinAttackRange(Vector3 targetPosition)
        {
            var delta = targetPosition - transform.position;
            return delta.sqrMagnitude <= GetAttackRange() * GetAttackRange();
        }

        private void ClearDetectionContext()
        {
            _detectWasDecaying = false;
            detectionTarget = null;
            detectionMeter = 0f;
            _memory.ClearDetectionTarget();
            if (!_memory.CurrentTargetId.IsValid)
            {
                _memory.ClearCurrentTarget();
            }
        }

        private void ClearTargetContext()
        {
            currentTarget = null;
            _memory.ClearCurrentTarget();
            ResetChaseDestinationTracking();
            ResetNavigationRecoveryBudget();
            ClearDetectionContext();
            ResetHideSpotRevealGrace();
        }

        private void ClearSearchContext()
        {
            currentTarget = null;
            _memory.ClearCurrentTarget();
            ClearDetectionContext();
            ClearSearchRuntimeContext();
        }

        private void InvalidateDetectionTarget()
        {
            ClearDetectionContext();
            currentState = StalkerState.PATROL;
            SetCurrentPatrolDestination();
        }

        private void InvalidateCurrentTarget()
        {
            ClearTargetContext();
            ResetHideSpotRevealGrace();
            currentState = StalkerState.PATROL;
            SetCurrentPatrolDestination();
        }

        private void ResetSearchLkpSniffRuntime()
        {
            _searchLkpSniffActive = false;
            _searchLkpSniffElapsed = 0f;
            _searchLkpSniffCompletedForCurrentSearch = false;
        }

        private void ResetSearchPointHoldRuntime()
        {
            _searchPointHoldActive = false;
            _searchPointHoldElapsed = 0f;

            _searchPointHoldObjectiveKind =
                StalkerNavigationObjectiveKind.None;

            _searchPointHoldCandidateNodeId = -1;
        }

        private bool TickSearchPointHold()
        {
            if (_searchContext == null)
            {
                ResetSearchPointHoldRuntime();
                return false;
            }

            //
            // Continue an already-started Search Hold.
            //
            if (_searchPointHoldActive)
            {
                //
                // Stop() also clears the accepted destination cache.
                // That is intentional: while holding, the Stalker must
                // remain physically stationary.
                //
                _navigation?.Stop();

                _searchPointHoldElapsed +=
                    CurrentSimulationDeltaSeconds;

                var duration =
                    Mathf.Max(
                        0.1f,
                        searchPointHoldDurationSeconds);

                if (_searchPointHoldElapsed < duration)
                {
                    return true;
                }

                var completedObjectiveKind =
                    _searchPointHoldObjectiveKind;

                var completedCandidateNodeId =
                    _searchPointHoldCandidateNodeId;

                ResetSearchPointHoldRuntime();

                //
                // Candidate arrival is considered complete only AFTER
                // the Search Hold has finished.
                //
                if (completedObjectiveKind
                        == StalkerNavigationObjectiveKind.SearchCandidate
                    && completedCandidateNodeId >= 0
                    && searchCandidateNodeId
                        == completedCandidateNodeId)
                {
                    MarkSearchCandidateReached();
                }

                return false;
            }

            //
            // A hold can only start after physically reaching the
            // currently accepted search destination.
            //
            if (_navigation == null
                || !_navigation.HasActiveDestination
                || !_navigation.HasArrived())
            {
                return false;
            }

            var objectiveKind =
                _navigationObjectiveKey.Kind;

            //
            // HideSpotInspection already has its own dedicated
            // investigation/inspection timing and must not be affected.
            //
            if (objectiveKind
                    != StalkerNavigationObjectiveKind.SearchOriginLkp
                && objectiveKind
                    != StalkerNavigationObjectiveKind.SearchCandidate)
            {
                return false;
            }

            //
            // Visual Last Known Position already uses the dedicated
            // Sniff presentation hold.
            //
            // Do not add another 3-second Search hold on top of Sniff.
            //
            if (objectiveKind
                    == StalkerNavigationObjectiveKind.SearchOriginLkp
                && _searchContext.Source
                    == StalkerSearchSource.VisualTargetLoss)
            {
                return false;
            }

            _searchPointHoldActive = true;
            _searchPointHoldElapsed = 0f;

            _searchPointHoldObjectiveKind =
                objectiveKind;

            _searchPointHoldCandidateNodeId =
                objectiveKind
                    == StalkerNavigationObjectiveKind.SearchCandidate
                    ? searchCandidateNodeId
                    : -1;

            //
            // Reset the path immediately so NavMeshAgent does not
            // continue sliding while the Search animation plays.
            //
            _navigation.Stop();

            return true;
        }

        private bool TickSearchLkpSniff()
        {
            //
            // Sniff is only a presentation hold for visual
            // Last Known Position search.
            //
            // HeardNoise SEARCH must never use this behavior.
            //
            if (_searchContext == null
                || _searchContext.Source != StalkerSearchSource.VisualTargetLoss)
            {
                if (_searchLkpSniffActive)
                {
                    _searchLkpSniffActive = false;
                    _searchLkpSniffElapsed = 0f;
                }

                return false;
            }

            //
            // Continue an already-started sniff.
            //
            if (_searchLkpSniffActive)
            {
                _navigation?.Stop();

                _searchLkpSniffElapsed += CurrentSimulationDeltaSeconds;
                var duration = Mathf.Max(
                    0.1f,
                    searchLkpSniffDurationSeconds);

                if (_searchLkpSniffElapsed < duration)
                {
                    return true;
                }

                _searchLkpSniffElapsed = duration;
                _searchLkpSniffActive = false;
                _searchLkpSniffCompletedForCurrentSearch = true;
                return false;
            }

            //
            // Only sniff once for this visual SEARCH episode.
            //
            if (_searchLkpSniffCompletedForCurrentSearch)
            {
                return false;
            }

            //
            // Sniff only when the current navigation objective is
            // the ORIGINAL Last Known Position, not a later
            // SearchCandidate / HideSpot / hearing hypothesis.
            //
            if (_navigation == null
                || !_navigation.HasActiveDestination
                || _navigationObjectiveKey.Kind != StalkerNavigationObjectiveKind.SearchOriginLkp
                || !_navigation.HasArrived())
            {
                return false;
            }

            //
            // Arrival confirmed.
            // Stop movement and expose a presentation-only Sniff.
            //
            _navigation.Stop();
            _searchLkpSniffActive = true;
            _searchLkpSniffElapsed = 0f;
            if (_searchLkpSniffOrdinal == int.MaxValue)
            {
                _searchLkpSniffOrdinal = 1;
            }
            else
            {
                _searchLkpSniffOrdinal++;
            }

            return true;
        }

        private void ClearSearchRuntimeContext()
        {
            ResetSearchLkpSniffRuntime();
            ResetSearchPointHoldRuntime();

            searchElapsedTime = 0f;
            _searchContext = null;

            _hidingInvestigation?.Reset();

            searchCandidateNodeId = -1;

            _searchCandidatePlanningExhausted = false;
        }

        private bool ShouldUseScenarioMonsterParameters()
        {
            return !_aedv2ProfileOwnsTuning
                && (useScenarioMonsterOverrides || _managedFixedMonsterParameters)
                && _hasScenarioMonsterParameters
                && _scenarioMonsterParameters != null;
        }

        private bool RefreshCrowdedPatrolDestination()
        {
            if (!useSmartPatrolDirector || _strategicPatrolRuntime == null)
            {
                return false;
            }

            if (!_strategicPatrolRuntime.ShouldSeekPlayers || _currentSimulationStep.Time.Seconds < V02ProactiveSeekPausedUntil)
            {
                var previousTarget = _crowdedPatrolTargetRegion;
                _crowdedPatrolTargetRegion = RegionId.Invalid;
                _nextCrowdedPatrolRefreshSeconds = 0d;
                if (!previousTarget.IsValid
                    || _roomSweepGlobalPlanner.CurrentObjective.TargetRoomRegionId
                        != previousTarget)
                {
                    return false;
                }

                ReplanRoomSweepAfterStrategicChange();
                return true;
            }

            var nowSeconds = _currentSimulationStep.Time.Seconds;
            if (nowSeconds < _nextCrowdedPatrolRefreshSeconds
                || !ResolveCurrentRoomSweepLocation(out _, out var currentRegionId))
            {
                return false;
            }

            _nextCrowdedPatrolRefreshSeconds = nowSeconds + 2.5d;
            var hasTarget = _strategicPatrolRuntime.TryGetCrowdedTarget(
                currentRegionId,
                _rejectedRoomSweepGlobalRegionIds,
                out var targetRegion);
            var objective = _roomSweepGlobalPlanner.CurrentObjective;
            var wasCrowdedTarget = _crowdedPatrolTargetRegion.IsValid;
            _crowdedPatrolTargetRegion = hasTarget
                ? targetRegion
                : RegionId.Invalid;

            if ((hasTarget && objective.TargetRoomRegionId == targetRegion)
                || (!hasTarget && !wasCrowdedTarget))
            {
                return false;
            }

            ReplanRoomSweepAfterStrategicChange();
            return true;
        }

        private void ReplanRoomSweepAfterStrategicChange()
        {
            _roomSweepGlobalPlanner.Invalidate(
                RoomSweepGlobalObjectiveInvalidationReason.StrategicPolicyChanged);
            _navigation.Stop();
            ClearRoomSweepSelfProbeScan();
            ClearRoomSweepDestination();
            if (!SetRoomSweepPatrolDestination())
            {
                ActivateRoomSweepPatrolFallback();
            }
        }

        private float ClampDetectionMeter(float value)
        {
            return Mathf.Clamp(value, 0f, GetDetectionMeterFull());
        }

        private float GetDetectionMeterFull()
        {
            return Mathf.Max(0.0001f, detectionMeterFull);
        }

        private float GetDetectionFillRate()
        {
            float secondsOverride = _automaticAdaptiveDetectionSeconds ?? RemoteFixedBalanceSnapshot.GameplayValue("stalkerDetectSeconds", 0f);
            if (secondsOverride > 0f) return GetDetectionMeterFull() / secondsOverride;
            if (PurgeTier >= 0) return GetDetectionMeterFull() / PurgeDetectSeconds;
            var value =
                ShouldUseScenarioMonsterParameters()
                    ? (float)_scenarioMonsterParameters.DetectionFillRate
                    : detectionFillRate;

            return Mathf.Max(0f, value);
        }

        private float GetDetectionDecayRate()
        {
            float secondsOverride = RemoteFixedBalanceSnapshot.GameplayValue("stalkerForgetSeconds", 0f);
            if (secondsOverride > 0f) return GetDetectionMeterFull() / secondsOverride;
            if (PurgeTier >= 1) { float seconds = PurgeTier switch { 1 => 1f, 2 => 1.5f, _ => 3f }; return GetDetectionMeterFull() / seconds; }
            var value =
                ShouldUseScenarioMonsterParameters()
                    ? (float)_scenarioMonsterParameters.DetectionDecayRate
                    : detectionDecayRate;

            return Mathf.Max(0f, value);
        }

        private float GetSearchDuration()
        {
            float secondsOverride = _automaticAdaptiveSearchSeconds ?? RemoteFixedBalanceSnapshot.GameplayValue("stalkerSearchSeconds", 0f);
            if (secondsOverride > 0f) return secondsOverride;
            if(_purgeControlled && _purgeHunting) return 75f;
            var value =
                ShouldUseScenarioMonsterParameters()
                    ? (float)_scenarioMonsterParameters.SearchDuration
                    : searchDuration;

            return Mathf.Max(0f, value);
        }

        private float GetChaseSpeed()
        {
            if(_purgeControlled) return _purgeChaseSpeed;
            if (_automaticAdaptiveChaseSpeed.HasValue) return _automaticAdaptiveChaseSpeed.Value;
            if (_hasRemoteFixedSpeeds)
                return _remoteFixedChaseSpeed;
            var value =
                ShouldUseScenarioMonsterParameters()
                    ? (float)_scenarioMonsterParameters.ChaseSpeed
                    : chaseSpeed;

            return Mathf.Max(0f, value);
        }

        private float GetChaseDestinationRefreshDistance()
        {
            return Mathf.Max(0f, chaseDestinationRefreshDistance);
        }

        private float GetChaseDestinationRefreshInterval()
        {
            return Mathf.Max(0f, chaseDestinationRefreshInterval);
        }

        private float GetAttackRange()
        {
            float range = Mathf.Max(0f, attackRange);
            return PurgeTier == 0 ? Mathf.Min(range, 2f) : range;
        }

        private float GetAttackWindup()
        {
            return Mathf.Max(0f, attackWindup);
        }

        private float GetAttackRecovery()
        {
            return Mathf.Max(0f, attackRecovery);
        }

        private float GetAttackDamage()
        {
            return Mathf.Max(0f, RemoteFixedBalanceSnapshot.GameplayValue("stalkerDamage", attackDamage));
        }

        private float CurrentSimulationDeltaSeconds => _currentSimulationDeltaSeconds;

        private float CurrentSimulationTimeSeconds => (float)_currentSimulationSeconds;

        private bool HasTypedTargetFrame => _currentVisibleTargetCandidates != null || _currentTargetStatuses != null;

        private bool TryGetUniqueTargetStatus(PlayerId playerId, out StalkerTargetEligibilityResult eligibility)
        {
            return StalkerTargetStatusLookup.TryGetUnique(_currentTargetStatuses, playerId, out eligibility);
        }

        private bool TryGetUniqueTargetStatusDetail(PlayerId playerId, out StalkerTargetStatus status)
        {
            return StalkerTargetStatusLookup.TryGetUniqueStatus(_currentTargetStatuses, playerId, out status);
        }

        private bool TryGetUniqueVisibleTargetCandidate(
            PlayerId playerId,
            out StalkerTargetCandidate candidate,
            out bool hasDuplicate)
        {
            return StalkerTargetCandidateLookup.TryGetUnique(
                _currentVisibleTargetCandidates,
                playerId,
                out candidate,
                out hasDuplicate);
        }

        private void StopAgentPath()
        {
            CancelWorldInteraction("stop-agent-path");
            ClearRoomSweepSelfProbeScan();
            _hidingInvestigation?.Reset();
            ResetChaseDestinationTracking();
            ClearNavigationObjective();
            _navigation?.Stop();
        }

        private void TickNavigationRecovery()
        {
            if (_navigation == null || !IsLocomotionState())
            {
                return;
            }

            var pathStatus = _navigation.GetPathStatus();
            var executionStatus = _navigation.GetExecutionStatus();
            if (executionStatus != NavigationExecutionStatus.Failed
                && executionStatus != NavigationExecutionStatus.NoProgress
                && executionStatus != NavigationExecutionStatus.Stuck)
            {
                return;
            }

            var failureReason = _navigation.CurrentFailureReason;
            if (failureReason == NavigationFailureReason.None)
            {
                failureReason = ResolveNavigationFailureReason(pathStatus, executionStatus);
            }

            if (failureReason == NavigationFailureReason.AgentNotOnNavMesh)
            {
                if (_navigation.TryReattachToNearestNavMesh(
                        EmergencyNavMeshRecoverySampleDistance))
                {
                    _navigation.RecordRecoveryReason(
                        NavigationRecoveryReason.EmergencyNavMeshRecovery);

                    if (TryGetCurrentNavigationRecoveryDestination(
                            out var destination))
                    {
                        _navigation.RequestDestination(
                            destination,
                            NavigationRequestIntent.RecoveryRepath);

                        _navigation.RecordRecoveryReason(
                            NavigationRecoveryReason.EmergencyNavMeshRecovery);
                    }
                }

                return;
            }

            LogDiagnosticWarning(
                $"[STK NAV DIAG] state={currentState} " +
                $"path={pathStatus} execution={executionStatus} failure={failureReason} " +
                $"currentNode={_blackboard.CurrentSpatialNodeId} " +
                $"destinationNode={_blackboard.DestinationSpatialNodeId} " +
                $"position={transform.position}");

            if (TryBeginWorldInteractionForCurrentNavigation(failureReason))
            {
                return;
            }

            if (currentState == StalkerState.SEARCH)
            {
                HandleSearchNavigationFailure(failureReason);
                return;
            }

            if (currentState == StalkerState.CHASE)
            {
                HandleChaseNavigationFailure(failureReason);
                return;
            }

            if (currentState == StalkerState.PATROL)
            {
                HandlePatrolNavigationFailure(failureReason);
            }
        }

        private readonly NavigationProgressMonitor _stationaryRecovery = new NavigationProgressMonitor(
            new NavigationProgressSettings(.25f, .05f, .05f, 4.75f, 5f));

        private void TickStationaryRecovery()
        {
            bool hasDestination = TryGetCurrentNavigationRecoveryDestination(out var destination);
            if (_navigation == null || !IsLocomotionState() || _roomSweepSelfProbeScanActive
                || (currentState != StalkerState.PATROL && hasDestination
                    && Vector3.Distance(transform.position, destination) <= 1f))
            { _stationaryRecovery.Reset(); return; }
            _stationaryRecovery.Observe(transform.position, 0f, CurrentSimulationDeltaSeconds);
            if (_stationaryRecovery.State != NavigationProgressState.Stuck) return;
            _stationaryRecovery.Reset();
            if (currentState == StalkerState.PATROL && _navigation.HasArrived())
            {
                _navigationRecoveryAttemptUsed = true;
                HandlePatrolNavigationFailure(NavigationFailureReason.Stuck);
                return;
            }
            _navigationRecoveryAttemptUsed = false;
            if (!hasDestination)
            {
                if (currentState == StalkerState.PATROL) ActivateRoomSweepPatrolFallback();
                return;
            }
            _navigation.TryRecoverLocalPosition(destination);
            if (!TryIssueNavigationRecoveryRepath(NavigationRecoveryReason.EmergencyNavMeshRecovery))
            {
                if (currentState == StalkerState.PATROL) HandlePatrolNavigationFailure(NavigationFailureReason.Stuck);
                else if (currentState == StalkerState.SEARCH) HandleSearchNavigationFailure(NavigationFailureReason.Stuck);
                else HandleChaseNavigationFailure(NavigationFailureReason.Stuck);
            }
        }

        private bool TryIssueNavigationRecoveryRepath(NavigationRecoveryReason recoveryReason)
        {
            if (_navigationRecoveryAttemptUsed)
            {
                return false;
            }

            if (!TryGetCurrentNavigationRecoveryDestination(out var destination))
            {
                return false;
            }

            _navigation.RecordRecoveryReason(recoveryReason);
            _navigationRecoveryAttemptUsed = true;
            var result = _navigation.RequestDestination(destination, NavigationRequestIntent.RecoveryRepath);
            if (result.IsAccepted)
            {
                _navigation.RecordRecoveryReason(recoveryReason);
            }

            return result.IsAccepted;
        }

        private void HandlePatrolNavigationFailure(NavigationFailureReason failureReason)
        {
            if (_roomSweepFallbackNodeId >= 0)
            {
                _rejectedRoomSweepFallbackNodeIds.Add(_roomSweepFallbackNodeId);
                _roomSweepFallbackNodeId = -1;
                _navigation?.Stop();
                ClearRoomSweepDestination();
                ActivateRoomSweepPatrolFallback();
                return;
            }

            HandleRoomSweepNavigationFailure(failureReason);
        }

        private void HandleRoomSweepNavigationFailure(NavigationFailureReason failureReason)
        {
            if (IsNavigationAgentUnavailableFailure(failureReason))
            {
                return;
            }

            if (IsNavigationExecutionRetryableFailure(failureReason)
                && HasRecoveryBudgetForCurrentObjective()
                && TryIssueNavigationRecoveryRepath(ToSameObjectiveRecoveryReason(failureReason)))
            {
                return;
            }

            var objectiveKind = _navigationObjectiveKey.Kind;
            var destinationNodeId = _blackboard.DestinationSpatialNodeId;
            _navigation?.Stop();

            if (objectiveKind == StalkerNavigationObjectiveKind.RoomSweepProbe)
            {
                var shouldSkipCurrentRoom = ShouldSkipRoomSweepCurrentRoomAfterProbeFailure();
                if (destinationNodeId >= 0)
                {
                    RejectRoomSweepProbeWithDiagnostic(
                        destinationNodeId,
                        GetRoomSweepNavigationRejectionCategory(failureReason),
                        failureReason);
                }

                _navigation?.RecordRecoveryReason(NavigationRecoveryReason.AlternateLocalCandidate);
                ClearRoomSweepDestination();
                if (shouldSkipCurrentRoom
                    && ResolveCurrentRoomSweepLocation(out _, out var currentRegionId)
                    && IsRoomSweepRoomRegion(currentRegionId))
                {
                    _roomSweepCoverageMemory.MarkRegionCleared(currentRegionId);
                    _roomSweepPlanner?.ClearRejectedProbes();
                    CompleteRoomSweepCurrentRoomObjective(currentRegionId);
                    ResetRoomSweepProbeFailureAnchor();
                    if (TrySetRoomSweepTransitDestinationWithGlobalAlternates(
                            RoomSweepGlobalObjectiveInvalidationReason.NavigationRecoveryFailed,
                            out var recoveryReason))
                    {
                        _navigation?.RecordRecoveryReason(recoveryReason == NavigationRecoveryReason.None
                            ? NavigationRecoveryReason.AlternateGlobalObjective
                            : recoveryReason);
                        return;
                    }
                }

                if (_roomSweepPlanner != null && _roomSweepPlanner.IsExhausted)
                {
                    ResetRoomSweepProbeFailureAnchor();
                    ActivateRoomSweepPatrolFallback();
                    return;
                }

                if (SetRoomSweepPatrolDestination())
                {
                    _navigation?.RecordRecoveryReason(NavigationRecoveryReason.AlternateLocalCandidate);
                    return;
                }

                ResetRoomSweepProbeFailureAnchor();
                ActivateRoomSweepPatrolFallback();
                return;
            }

            if (objectiveKind == StalkerNavigationObjectiveKind.RoomSweepTransit)
            {
                if (destinationNodeId >= 0)
                {
                    _rejectedRoomSweepTransitNodeIds.Add(destinationNodeId);
                }

                _navigation?.RecordRecoveryReason(NavigationRecoveryReason.AlternateLocalCandidate);
                ClearRoomSweepDestination();
                if (TrySetRoomSweepTransitDestinationWithGlobalAlternates(
                        RoomSweepGlobalObjectiveInvalidationReason.NavigationRecoveryFailed,
                        out var recoveryReason))
                {
                    _navigation?.RecordRecoveryReason(recoveryReason == NavigationRecoveryReason.None
                        ? NavigationRecoveryReason.AlternateLocalCandidate
                        : recoveryReason);
                    return;
                }

                ActivateRoomSweepPatrolFallback();
                return;
            }

            ActivateRoomSweepPatrolFallback();
        }

        private bool ShouldSkipRoomSweepCurrentRoomAfterProbeFailure()
        {
            if (!ResolveCurrentRoomSweepLocation(out var currentNodeId, out var currentRegionId)
                || !IsRoomSweepRoomRegion(currentRegionId))
            {
                ResetRoomSweepProbeFailureAnchor();
                return false;
            }

            if (_roomSweepProbeFailureAnchorNodeId != currentNodeId
                || _roomSweepProbeFailureAnchorRegionId != currentRegionId)
            {
                _roomSweepProbeFailureAnchorNodeId = currentNodeId;
                _roomSweepProbeFailureAnchorRegionId = currentRegionId;
                _roomSweepProbeFailureCountForAnchor = 0;
            }

            _roomSweepProbeFailureCountForAnchor++;
            return _roomSweepProbeFailureCountForAnchor >= MaxRoomSweepProbeFailuresPerAnchor;
        }

        private void ResetRoomSweepProbeFailureAnchor()
        {
            _roomSweepProbeFailureAnchorNodeId = -1;
            _roomSweepProbeFailureAnchorRegionId = RegionId.Invalid;
            _roomSweepProbeFailureCountForAnchor = 0;
        }

        private void HandleSearchNavigationFailure(NavigationFailureReason failureReason)
        {
            if (IsSearchRetryableFailure(failureReason)
                && HasRecoveryBudgetForCurrentObjective()
                && TryIssueNavigationRecoveryRepath(ToSameObjectiveRecoveryReason(failureReason)))
            {
                return;
            }

            var failedObjective =
                _navigationObjectiveKey;

            if (failedObjective.Kind ==
                StalkerNavigationObjectiveKind.HideSpotInspection)
            {
                _hidingInvestigation?.Reset();
            }

            searchCandidateNodeId = -1;
            _blackboard.DestinationSpatialNodeId = -1;
            _navigation?.Stop();
            _navigation?.RecordRecoveryReason(NavigationRecoveryReason.AlternateLocalCandidate);
            _navigationObjectiveKey = StalkerNavigationObjectiveKey.None;
            ResetNavigationRecoveryBudget();
            _searchCandidatePlanningExhausted = false;
            if (!TryPlanNextSearchCandidate())
            {
                _navigation?.Stop();
                _navigation?.RecordRecoveryReason(NavigationRecoveryReason.None);
                return;
            }

            _navigation?.RecordRecoveryReason(NavigationRecoveryReason.AlternateLocalCandidate);
        }

        private void HandleChaseNavigationFailure(NavigationFailureReason failureReason)
        {
            if (IsChaseSameObjectiveRetryableFailure(failureReason)
                && HasRecoveryBudgetForCurrentObjective())
            {
                if (TryIssueNavigationRecoveryRepath(ToSameObjectiveRecoveryReason(failureReason)))
                {
                    return;
                }
            }

            if (IsChaseSameObjectiveRetryableFailure(failureReason)
                && !HasRecoveryBudgetForCurrentObjective())
            {
                EnterSearch();
            }
        }

        private void HandleTopologyBlockedByDoor()
        {
            _navigation?.RecordRecoveryReason(NavigationRecoveryReason.TopologyChangedRepath);
            switch (currentState)
            {
                case StalkerState.PATROL:
                    HandlePatrolNavigationFailure(NavigationFailureReason.DoorBlocked);
                    break;
                case StalkerState.SEARCH:
                    HandleSearchNavigationFailure(NavigationFailureReason.DoorBlocked);
                    break;
                case StalkerState.CHASE:
                    HandleChaseNavigationFailure(NavigationFailureReason.DoorBlocked);
                    break;
            }
        }

        private bool IsTopologyEdgeRelevantToCurrentNavigation(RegionId from, RegionId to)
        {
            if (_regionGraph == null || !IsLocomotionState())
            {
                return false;
            }

            if (!TryGetCurrentNavigationRegions(out var currentRegion, out var destinationRegion)
                || currentRegion == destinationRegion)
            {
                return false;
            }

            if (TryActiveNavigationPathUsesTopologyEdge(from, to))
            {
                return true;
            }

            var routeCursor = currentRegion;
            var maxHops = _regionGraph.Regions?.Count ?? 0;
            for (var hop = 0; hop < maxHops; hop++)
            {
                if (!_regionGraph.TryGetNextRegionOnRoute(routeCursor, destinationRegion, out var nextRegion)
                    || !nextRegion.IsValid)
                {
                    return false;
                }

                if ((routeCursor == from && nextRegion == to)
                    || (routeCursor == to && nextRegion == from))
                {
                    return true;
                }

                if (nextRegion == destinationRegion)
                {
                    return false;
                }

                routeCursor = nextRegion;
            }

            return false;
        }

        private bool TryGetCurrentNavigationRegions(out RegionId currentRegion, out RegionId destinationRegion)
        {
            currentRegion = RegionId.Invalid;
            destinationRegion = RegionId.Invalid;

            if (_spatialPatrolGraph == null
                || _regionGraph == null
                || !TryResolveNearestSpatialNode(transform.position, out var currentNodeId)
                || !_regionGraph.TryGetRegionForNode(currentNodeId, out currentRegion))
            {
                return false;
            }

            switch (currentState)
            {
                case StalkerState.CHASE:
                    return _hasLastChaseRequestedDestination
                        && TryResolveNearestSpatialNode(_lastChaseRequestedDestination, out var chaseDestinationNodeId)
                        && _regionGraph.TryGetRegionForNode(chaseDestinationNodeId, out destinationRegion);
                case StalkerState.SEARCH:
                    if (searchCandidateNodeId >= 0)
                    {
                        return _regionGraph.TryGetRegionForNode(searchCandidateNodeId, out destinationRegion);
                    }

                    return _searchContext != null
                        && TryResolveNearestSpatialNode(_searchContext.SearchOriginLKP, out var searchOriginNodeId)
                        && _regionGraph.TryGetRegionForNode(searchOriginNodeId, out destinationRegion);
                case StalkerState.PATROL:
                    return _blackboard.DestinationSpatialNodeId >= 0
                        && _regionGraph.TryGetRegionForNode(_blackboard.DestinationSpatialNodeId, out destinationRegion);
                default:
                    return false;
            }
        }

        private bool TryActiveNavigationPathUsesTopologyEdge(RegionId from, RegionId to)
        {
            if (_navigation == null
                || !_navigation.TryGetCurrentPathCorners(out var corners)
                || corners == null
                || corners.Length < 2)
            {
                return false;
            }

            return TryPathSegmentsUseTopologyEdge(corners, from, to);
        }

        private bool TryPathSegmentsUseTopologyEdge(IReadOnlyList<Vector3> corners, RegionId from, RegionId to)
        {
            if (corners == null || corners.Count < 2)
            {
                return false;
            }

            var previousRegion = RegionId.Invalid;
            for (var segmentIndex = 0; segmentIndex < corners.Count - 1; segmentIndex++)
            {
                var start = corners[segmentIndex];
                var end = corners[segmentIndex + 1];
                var segmentLength = Vector3.Distance(start, end);
                var sampleCount = Mathf.Clamp(
                    Mathf.CeilToInt(segmentLength / TopologyPathSegmentSampleSpacing),
                    1,
                    MaxTopologyPathSegmentSamples);

                for (var sample = 0; sample <= sampleCount; sample++)
                {
                    if (segmentIndex > 0 && sample == 0)
                    {
                        continue;
                    }

                    var point = Vector3.Lerp(start, end, (float)sample / sampleCount);
                    if (!TryResolveNearestSpatialNode(point, out var nodeId)
                        || !_regionGraph.TryGetRegionForNode(nodeId, out var regionId))
                    {
                        continue;
                    }

                    if (!previousRegion.IsValid)
                    {
                        previousRegion = regionId;
                        continue;
                    }

                    if (regionId == previousRegion)
                    {
                        continue;
                    }

                    if (!AreRegionsDirectlyAdjacent(previousRegion, regionId))
                    {
                        return false;
                    }

                    if (IsSameUndirectedRegionEdge(previousRegion, regionId, from, to))
                    {
                        return true;
                    }

                    previousRegion = regionId;
                }
            }

            return false;
        }

        private bool AreRegionsDirectlyAdjacent(RegionId a, RegionId b)
        {
            return _regionGraph != null
                && a.IsValid
                && b.IsValid
                && (_regionGraph.IsEdgeTraversable(a, b)
                    || _regionGraph.IsEdgeTraversable(b, a));
        }

        private static bool IsSameUndirectedRegionEdge(RegionId a, RegionId b, RegionId from, RegionId to)
        {
            return (a == from && b == to)
                || (a == to && b == from);
        }

        private static NavigationRecoveryReason ToSameObjectiveRecoveryReason(NavigationFailureReason failureReason)
        {
            switch (failureReason)
            {
                case NavigationFailureReason.DoorBlocked:
                    return NavigationRecoveryReason.TopologyChangedRepath;
                case NavigationFailureReason.PathStale:
                    return NavigationRecoveryReason.PathStaleRepath;
                default:
                    return NavigationRecoveryReason.RetryLogicalObjective;
            }
        }

        private static bool IsSearchRetryableFailure(NavigationFailureReason failureReason)
        {
            return IsNavigationExecutionRetryableFailure(failureReason);
        }

        private static bool IsSearchCandidateSpecificDestinationFailure(NavigationEvaluationStatus status)
        {
            return status == NavigationEvaluationStatus.DestinationInvalid
                || status == NavigationEvaluationStatus.Partial
                || status == NavigationEvaluationStatus.Invalid;
        }

        private static bool IsChaseSameObjectiveRetryableFailure(NavigationFailureReason failureReason)
        {
            return IsNavigationExecutionRetryableFailure(failureReason)
                || failureReason == NavigationFailureReason.PathPartial
                || failureReason == NavigationFailureReason.PathInvalid;
        }

        private static bool IsNavigationAgentUnavailableFailure(NavigationFailureReason failureReason)
        {
            return failureReason == NavigationFailureReason.AgentUnavailable
                || failureReason == NavigationFailureReason.AgentNotOnNavMesh;
        }

        private static bool IsNavigationExecutionRetryableFailure(NavigationFailureReason failureReason)
        {
            return failureReason == NavigationFailureReason.PathStale
                || failureReason == NavigationFailureReason.NoProgress
                || failureReason == NavigationFailureReason.Stuck
                || failureReason == NavigationFailureReason.PathPendingTimeout
                || failureReason == NavigationFailureReason.DoorBlocked;
        }

        private static NavigationFailureReason ResolveNavigationFailureReason(
            NavigationPathStatus pathStatus,
            NavigationExecutionStatus executionStatus)
        {
            switch (pathStatus)
            {
                case NavigationPathStatus.AgentUnavailable:
                    return NavigationFailureReason.AgentUnavailable;
                case NavigationPathStatus.AgentNotOnNavMesh:
                    return NavigationFailureReason.AgentNotOnNavMesh;
                case NavigationPathStatus.Partial:
                    return NavigationFailureReason.PathPartial;
                case NavigationPathStatus.Invalid:
                    return NavigationFailureReason.PathInvalid;
                case NavigationPathStatus.Stale:
                    return NavigationFailureReason.PathStale;
                case NavigationPathStatus.Pending:
                    return NavigationFailureReason.PathPendingTimeout;
            }

            return executionStatus == NavigationExecutionStatus.Stuck
                ? NavigationFailureReason.Stuck
                : NavigationFailureReason.NoProgress;
        }

        private bool IsLocomotionState()
        {
            return currentState == StalkerState.PATROL
                || currentState == StalkerState.CHASE
                || currentState == StalkerState.SEARCH;
        }

        private bool TryGetCurrentNavigationRecoveryDestination(out Vector3 destination)
        {
            destination = default;
            switch (currentState)
            {
                case StalkerState.PATROL:
                    return TryGetCurrentPatrolRecoveryDestination(out destination);
                case StalkerState.CHASE:
                    if (!_hasLastChaseRequestedDestination)
                    {
                        return false;
                    }

                    destination = _lastChaseRequestedDestination;
                    return true;
                case StalkerState.SEARCH:
                    if (_searchContext != null && searchCandidateNodeId >= 0 && _spatialPatrolGraph != null && _spatialPatrolGraph.TryGetNode(searchCandidateNodeId, out var searchNode))
                    {
                        destination = searchNode.Position;
                        return true;
                    }

                    if (_searchContext != null)
                    {
                        destination = _searchContext.SearchOriginLKP;
                        return true;
                    }

                    return false;
                default:
                    return false;
            }
        }

        private bool TryGetCurrentPatrolRecoveryDestination(out Vector3 destination)
        {
            destination = default;
            if (_spatialPatrolGraph != null
                && _spatialPatrolGraph.TryGetNode(_blackboard.DestinationSpatialNodeId, out var node))
            {
                destination = node.Position;
                return true;
            }

            return false;
        }

        private bool ShouldHoldChaseDuringTransientVisionLoss()
        {
            if (HasTypedTargetFrame && !_memory.HasLastKnownPosition)
            {
                return false;
            }

            var graceSeconds =
                Mathf.Max(0f, chaseVisualLossGraceSeconds);

            if (graceSeconds <= 0f)
            {
                return false;
            }

            _chaseVisualLossElapsed +=
                Mathf.Max(0f, CurrentSimulationDeltaSeconds);

            return _chaseVisualLossElapsed < graceSeconds;
        }

        private bool TryRetargetDuringChase(
            PlayerId currentTargetId,
            VisionObservation currentObservation)
        {
            if (_currentVisibleTargetCandidates == null)
            {
                return false;
            }

            var currentDistance =
                Vector3.Distance(
                    transform.position,
                    currentObservation.ObservedPosition);

            var attackRange = GetAttackRange();

            var cooldownReady =
                CurrentSimulationTimeSeconds
                - _lastChaseRetargetTimeSeconds
                >= Mathf.Max(
                    0f,
                    chaseRetargetCooldownSeconds);

            StalkerTargetCandidate bestCandidate = default;
            var hasBestCandidate = false;
            var bestDistance = float.PositiveInfinity;

            for (var i = 0;
                i < _currentVisibleTargetCandidates.Count;
                i++)
            {
                var candidate =
                    _currentVisibleTargetCandidates[i];

                if (candidate.Observation.PlayerId == currentTargetId
                    || !candidate.Eligibility.Eligible
                    || IsPlayerPressureBlocked(
                        candidate.Observation.PlayerId,
                        GetCurrentSimulationTime()))
                {
                    continue;
                }

                if (!TryGetUniqueTargetStatusDetail(
                        candidate.Observation.PlayerId,
                        out var status)
                    || status.IsHidden
                    || !status.Eligibility.Eligible)
                {
                    continue;
                }

                var distance =
                    Vector3.Distance(
                        transform.position,
                        candidate.Observation.ObservedPosition);

                var immediateAttackRetarget =
                    distance <= attackRange
                    && currentDistance > attackRange;

                var materiallyCloser =
                    cooldownReady
                    && currentDistance - distance
                        >= Mathf.Max(
                            0f,
                            chaseRetargetDistanceAdvantage);

                if (!immediateAttackRetarget
                    && !materiallyCloser)
                {
                    continue;
                }

                if (distance >= bestDistance)
                {
                    continue;
                }

                bestCandidate = candidate;
                bestDistance = distance;
                hasBestCandidate = true;
            }

            if (!hasBestCandidate)
            {
                return false;
            }

            var newObservation =
                bestCandidate.Observation;

            _memory.SetCurrentTarget(
                newObservation.PlayerId);

            if (!_memory.TryAcceptCurrentTargetObservation(
                    newObservation))
            {
                return false;
            }

            _memory.ClearDetectionTarget();

            _targetHistoryMemory.RecordTargetAcquired(
                newObservation.PlayerId,
                GetCurrentSimulationTime());

            var pressure =
                AddPlayerPressure(
                    newObservation.PlayerId,
                    playerPressureAcquireGain,
                    "chase-retarget");

            if (pressure >= playerPressureStopThreshold)
            {
                DisengagePressuredPlayer(
                    newObservation.PlayerId,
                    "chase-retarget");

                return true;
            }

            lastKnownPosition =
                _memory.LastKnownPosition;

            ResetChaseDestinationTracking();
            ResetNavigationRecoveryBudget();

            _lastChaseRetargetTimeSeconds =
                CurrentSimulationTimeSeconds;

            if (IsWithinAttackRange(
                    newObservation.ObservedPosition))
            {
                EnterAttack();
            }
            else
            {
                SetChaseDestination(
                    newObservation.ObservedPosition);
            }

            return true;
        }

        private bool TickHideSpotRevealGrace()
        {
            if (!_hideSpotRevealGraceActive)
            {
                return false;
            }

            _navigation?.Stop();

            var trackDuration =
                Mathf.Min(
                    Mathf.Max(0f, AppliedHideRevealTrackSeconds),
                    Mathf.Max(0f, AppliedHideRevealGraceSeconds));

            if (_hideSpotRevealGraceElapsed < trackDuration
                && TryGetRevealPlayerObservation(
                    _hideSpotRevealPlayerId,
                    out var observation))
            {
                TrackRevealedPlayerDuringGrace(observation);
            }
            else if (_memory.HasLastKnownPosition)
            {
                FacePositionDuringRevealGrace(
                    _memory.LastKnownPosition);
            }

            _hideSpotRevealGraceElapsed +=
                Mathf.Max(
                    0f,
                    CurrentSimulationDeltaSeconds);

            if (_hideSpotRevealGraceElapsed
                < Mathf.Max(
                    0f,
                    AppliedHideRevealGraceSeconds))
            {
                return true;
            }

            FinishHideSpotRevealGrace();

            return true;
        }

        private bool TryGetRevealPlayerObservation(
            PlayerId playerId,
            out VisionObservation observation)
        {
            observation = default;

            if (!playerId.IsValid)
            {
                return false;
            }

            if (!TryGetUniqueVisibleTargetCandidate(
                    playerId,
                    out var visibleCandidate,
                    out var hasDuplicate)
                || hasDuplicate)
            {
                return false;
            }

            observation =
                visibleCandidate.Observation;

            return true;
        }

        private void TrackRevealedPlayerDuringGrace(
            VisionObservation observation)
        {
            if (observation.PlayerId != _hideSpotRevealPlayerId)
            {
                return;
            }

            var playerPosition =
                observation.ObservedPosition;

            _memory.SetCurrentTarget(
                observation.PlayerId);
            _memory.TryAcceptCurrentTargetObservation(
                observation);

            lastKnownPosition =
                _memory.LastKnownPosition;

            FacePositionDuringRevealGrace(
                playerPosition);

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][REVEAL_TRACK] " +
                $"player={_hideSpotRevealPlayerId} " +
                $"position={playerPosition} " +
                $"elapsed={_hideSpotRevealGraceElapsed:F2}",
                this);
        }

        private void FacePositionDuringRevealGrace(
            Vector3 targetPosition)
        {
            var direction =
                targetPosition - transform.position;

            direction.y = 0f;

            if (direction.sqrMagnitude < 0.0001f)
            {
                return;
            }

            var desiredRotation =
                Quaternion.LookRotation(
                    direction.normalized,
                    Vector3.up);

            transform.rotation =
                Quaternion.RotateTowards(
                    transform.rotation,
                    desiredRotation,
                    540f * CurrentSimulationDeltaSeconds);
        }

        private void FinishHideSpotRevealGrace()
        {
            var revealedPlayerId =
                _hideSpotRevealPlayerId;

            _hideSpotRevealGraceActive = false;
            _hideSpotRevealGraceElapsed = 0f;
            _hideSpotRevealPlayerId = PlayerId.Invalid;

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][GRACE_END] " +
                $"player={revealedPlayerId} " +
                $"stalker={transform.position}",
                this);

            if (!revealedPlayerId.IsValid)
            {
                return;
            }

            if (_memory.CurrentTargetId != revealedPlayerId)
            {
                return;
            }

            currentState = StalkerState.CHASE;
            ResetChaseDestinationTracking();
            ResetNavigationRecoveryBudget();

            if (_memory.HasLastKnownPosition)
            {
                SetChaseDestination(
                    _memory.LastKnownPosition);
            }

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHideFlow,
                $"[STK_HIDE_FLOW][GRACE_TO_CHASE] " +
                $"player={revealedPlayerId} " +
                $"lkp={_memory.LastKnownPosition}",
                this);
        }


        private void ResetChaseDestinationTracking()
        {
            _nextFloodedChasePathAttempt = 0d;
            _hasLastChaseRequestedDestination = false;
            _lastChaseRequestedDestination = default;
            _chaseDestinationRefreshElapsed = 0f;
            _chaseVisualLossElapsed = 0f;
            _hasPreviousChaseObservation = false;
            _previousChaseObservedPosition = default;
            _previousChaseObservationTimeSeconds = 0f;
            _nextChaseRuntimeDiagnosticTime = 0d;
            _hasChaseDiagnosticVisibilityState = false;
            _lastChaseDiagnosticVisible = false;
        }

        private void ResetHideSpotRevealGrace()
        {
            _v02HideRevealCaptured = false;
            _hideSpotRevealGraceActive = false;
            _hideSpotRevealGraceElapsed = 0f;
            _hideSpotRevealPlayerId = PlayerId.Invalid;
        }

        private void ResetNavigationRecoveryBudget()
        {
            _navigationRecoveryAttemptUsed = false;
        }

        private void SetNavigationObjective(StalkerNavigationObjectiveKey objectiveKey)
        {
            if (!_navigationObjectiveKey.Equals(objectiveKey))
            {
                _navigationObjectiveKey = objectiveKey;
                ResetNavigationRecoveryBudget();
            }
        }

        private void ClearNavigationObjective()
        {
            _navigationObjectiveKey = StalkerNavigationObjectiveKey.None;
            ResetNavigationRecoveryBudget();
            _navigation?.RecordRecoveryReason(NavigationRecoveryReason.None);
        }

        private bool HasRecoveryBudgetForCurrentObjective()
        {
            return !_navigationRecoveryAttemptUsed;
        }

        private void SetCurrentPatrolDestination()
        {
            ResetRoomSweepFallbackState();
            if (!SetRoomSweepPatrolDestination())
            {
                ActivateRoomSweepPatrolFallback();
            }
        }

        private bool EnsureStalkerSpatialRuntimeInitialized()
        {
            if (_regionGraph != null
                && _coverageMemory != null
                && _localPatrolSelector != null
                && _searchPlanner != null)
            {
                return true;
            }

            if (!EnsureSpatialGraphBuilt())
            {
                regionGraphFallbackReason = RegionGraphFallbackReason.MissingRegionGraph;
                return false;
            }

            if (regionGraphAsset == null)
            {
                regionGraphFallbackReason = RegionGraphFallbackReason.MissingRegionGraph;
                return false;
            }

            _regionGraph = regionGraphAsset.BuildRuntimeGraph();
            var validation = RegionGraph.Validate(_regionGraph, _spatialPatrolGraph);
            if (validation != RegionGraphValidationFailure.None)
            {
                regionGraphFallbackReason = validation == RegionGraphValidationFailure.SpatialGraphCompatibilityMismatch
                    ? RegionGraphFallbackReason.SpatialGraphCompatibilityMismatch
                    : RegionGraphFallbackReason.MalformedRegionGraph;
                _regionGraph = null;
                return false;
            }

            _coverageMemory = new CoverageMemory(_spatialPatrolGraph.NodeCount, _regionGraph);
            _localPatrolSelector = new LocalPatrolSelector(
                _spatialPatrolGraph,
                _regionGraph,
                _coverageMemory,
                candidateBfsDepth,
                HasCompletePathTo);
            _searchPlanner = new StalkerSearchPlanner(
                _spatialPatrolGraph,
                _regionGraph,
                _coverageMemory,
                EvaluateSearchPath);
            return true;
        }

        private bool EnsureRoomSweepPatrolInitialized()
        {
            if (_roomSweepCoverageMemory != null
                && _roomSweepPlanner != null
                && _roomSweepGlobalPlanner != null)
            {
                EnsureStrategicPatrolRuntimeInitialized();
                return true;
            }

            if (!EnsureStalkerSpatialRuntimeInitialized())
            {
                return false;
            }

            _roomSweepCoverageMemory = new RoomSweepCoverageMemory();
            _roomSweepPlanner = _hasPatrolVariationSeed
                ? new RoomSweepPlanner(
                    _spatialPatrolGraph,
                    _regionGraph,
                    _roomSweepCoverageMemory,
                    _patrolVariationSeed)
                : new RoomSweepPlanner(
                    _spatialPatrolGraph,
                    _regionGraph,
                    _roomSweepCoverageMemory);
            _roomSweepGlobalPlanner = _hasPatrolVariationSeed
                ? new RoomSweepGlobalPlanner(
                    _regionGraph,
                    _roomSweepCoverageMemory,
                    _patrolVariationSeed,
                    _patrolNearOptimalHopSlack)
                : new RoomSweepGlobalPlanner(
                    _regionGraph,
                    _roomSweepCoverageMemory);
            _roomSweepGlobalPlanner.ConfigureZone(_patrolZone);
            EnsureStrategicPatrolRuntimeInitialized();
            return true;
        }

        private void EnsureStrategicPatrolRuntimeInitialized()
        {
            if (_roomSweepGlobalPlanner == null)
            {
                return;
            }

            if (!useSmartPatrolDirector)
            {
                _roomSweepGlobalPlanner.ConfigureTargetStrategy(null);
                return;
            }

            if (_regionGraph == null
                || _coverageMemory == null
                || _roomSweepCoverageMemory == null)
            {
                return;
            }

            if (smartPatrolSettings == null)
            {
                smartPatrolSettings = new StalkerSmartPatrolSettings();
            }

            if (_strategicPatrolRuntime == null)
            {
                _strategicPatrolRuntime = new StalkerStrategicPatrolRuntime(
                    _regionGraph,
                    _coverageMemory,
                    _roomSweepCoverageMemory,
                    smartPatrolSettings,
                    _hasPatrolVariationSeed ? _patrolVariationSeed : 0);
            }

            _roomSweepGlobalPlanner.ConfigureTargetStrategy(
                _strategicPatrolRuntime.TargetStrategy);
        }

        private bool EnsureSpatialGraphBuilt()
        {
            if (_spatialPatrolGraph != null && !_spatialPatrolGraph.IsEmpty)
            {
                return true;
            }

            _spatialPatrolGraph = NavMeshSpatialGraphBuilder.Build();
            return _spatialPatrolGraph != null && !_spatialPatrolGraph.IsEmpty;
        }

        private bool SetRoomSweepPatrolDestination()
        {
            if (UseFloodedPurgePatrol) return false;
            if (!EnsureRoomSweepPatrolInitialized())
            {
                return false;
            }

            if (!ResolveCurrentRoomSweepLocation(out var currentNodeId, out var currentRegionId))
            {
                regionGraphFallbackReason = RegionGraphFallbackReason.InvalidNodeToRegionMap;
                ClearRoomSweepDestination();
                return false;
            }

            LogRoomSweepPlanningLocation(currentNodeId, currentRegionId);
            var currentRoomResult = TryBeginOrContinueCurrentRoomSweep(currentNodeId, currentRegionId);
            LogRoomSweepCurrentRoomResult(currentNodeId, currentRegionId, currentRoomResult);
            switch (currentRoomResult)
            {
                case RoomSweepCurrentRoomResult.DestinationSet:
                    return true;
                case RoomSweepCurrentRoomResult.NotApplicable:
                    return TrySetRoomSweepTransitDestinationWithGlobalAlternates(out _);
                case RoomSweepCurrentRoomResult.RoomCleared:
                    _strategicPatrolRuntime?.RecordCompletedRoomSweep(
                        currentRegionId);

                    CompleteRoomSweepCurrentRoomObjective(
                        currentRegionId);

                    return TrySetRoomSweepTransitDestinationWithGlobalAlternates(
                        RoomSweepGlobalObjectiveInvalidationReason.TargetCleared,
                        out _);
                case RoomSweepCurrentRoomResult.Exhausted:
                case RoomSweepCurrentRoomResult.Failed:
                default:
                    return false;
            }
        }

        private void LogRoomSweepSuppressLegacyGateOnce()
        {
            if (_roomSweepSuppressLegacyGateLogged)
            {
                return;
            }

            _roomSweepSuppressLegacyGateLogged = true;
            LogDiagnosticWarning(
                "[STK ROOM SWEEP GATE DIAG] update-suppress-legacy-gate "
                + $"SuppressLegacyUpdateSimulation={SuppressLegacyUpdateSimulation} "
                + $"enabled={enabled} "
                + $"gameObject.activeInHierarchy={(gameObject != null && gameObject.activeInHierarchy)} "
                + $"currentState={currentState}");
        }

        private void LogRoomSweepNavigationGateOnce()
        {
            var navigationUsable = CanUseNavigation();
            if (navigationUsable)
            {
                if (_roomSweepNavigationGateUsableLogged)
                {
                    return;
                }

                _roomSweepNavigationGateUsableLogged = true;
            }
            else
            {
                if (_roomSweepNavigationGateBlockedLogged)
                {
                    return;
                }

                _roomSweepNavigationGateBlockedLogged = true;
            }

            var agent = GetComponent<NavMeshAgent>();
            var agentExists = agent != null;
            LogDiagnosticWarning(
                "[STK ROOM SWEEP GATE DIAG] navigation-gate "
                + $"navigationUsable={navigationUsable} "
                + $"navigationNull={_navigation == null} "
                + $"navMeshAgentComponentExists={agentExists} "
                + $"agentEnabled={(agentExists && agent.enabled)} "
                + $"agentIsOnNavMesh={(agentExists && agent.isOnNavMesh)} "
                + $"agentIsActiveAndEnabled={(agentExists && agent.isActiveAndEnabled)} "
                + $"transformPosition={transform.position} "
                + $"currentState={currentState}");
        }

        private bool TryCancelCompletedActiveRoomSweepProbe()
        {
            if (!TryProcessActiveRoomSweepProbeVisualCoverage(out var clearedRoomRegionId))
            {
                return false;
            }

            _strategicPatrolRuntime?.RecordCompletedRoomSweep(
                clearedRoomRegionId);

            CompleteRoomSweepCurrentRoomObjective(
                clearedRoomRegionId);

            _navigation?.Stop();
            ClearRoomSweepDestination();
            return true;
        }

        private bool TryProcessActiveRoomSweepProbeVisualCoverage(out RegionId clearedRoomRegionId)
        {
            clearedRoomRegionId = RegionId.Invalid;
            if (_navigationObjectiveKey.Kind != StalkerNavigationObjectiveKind.RoomSweepProbe
                || _roomSweepPlanner == null
                || !_roomSweepPlanner.CurrentRegionId.IsValid
                || !ResolveCurrentRoomSweepLocation(out var currentNodeId, out var currentRegionId)
                || _roomSweepPlanner.CurrentRegionId != currentRegionId
                || !IsRoomSweepRoomRegion(currentRegionId)
                || _roomSweepCoverageMemory.IsRegionCleared(currentRegionId))
            {
                return false;
            }

            UpdateRoomSweepVisualCoverage(currentRegionId);
            LogRoomSweepResidualProbesOnce(currentNodeId, currentRegionId);
            if (!_roomSweepPlanner.IsFullyObserved)
            {
                return false;
            }

            _roomSweepCoverageMemory.MarkRegionCleared(currentRegionId);
            clearedRoomRegionId = currentRegionId;
            return true;
        }

        private RoomSweepCurrentRoomResult TryBeginOrContinueCurrentRoomSweep(int currentNodeId, RegionId currentRegionId)
        {
            if (!IsRoomSweepRoomRegion(currentRegionId))
            {
                return RoomSweepCurrentRoomResult.NotApplicable;
            }

            if (_roomSweepCoverageMemory.IsRegionCleared(currentRegionId))
            {
                return RoomSweepCurrentRoomResult.NotApplicable;
            }

            if (_roomSweepPlanner.CurrentRegionId != currentRegionId
                && !_roomSweepPlanner.TryBeginRegion(currentRegionId))
            {
                return RoomSweepCurrentRoomResult.Failed;
            }

            UpdateRoomSweepVisualCoverage(currentRegionId);
            LogRoomSweepResidualProbesOnce(currentNodeId, currentRegionId);
            if (_roomSweepPlanner.IsFullyObserved)
            {
                _roomSweepCoverageMemory.MarkRegionCleared(currentRegionId);
                return RoomSweepCurrentRoomResult.RoomCleared;
            }

            if (TrySetRoomSweepProbeDestination(currentNodeId, currentRegionId))
            {
                return RoomSweepCurrentRoomResult.DestinationSet;
            }

            if (_roomSweepPlanner.IsExhausted)
            {
                return RoomSweepCurrentRoomResult.Exhausted;
            }

            regionGraphFallbackReason = RegionGraphFallbackReason.NoCompleteLocalPath;
            return RoomSweepCurrentRoomResult.Failed;
        }

        private void CompleteRoomSweepCurrentRoomObjective(RegionId currentRegionId)
        {
            if (_roomSweepGlobalPlanner == null)
            {
                return;
            }

            var objective = _roomSweepGlobalPlanner.CurrentObjective;
            if (objective.IsValid
                && (objective.TargetRoomRegionId == currentRegionId
                    || _roomSweepCoverageMemory.IsRegionCleared(objective.TargetRoomRegionId)))
            {
                _roomSweepGlobalPlanner.Invalidate(RoomSweepGlobalObjectiveInvalidationReason.TargetCleared);
            }

            _rejectedRoomSweepTransitNodeIds.Clear();
        }

        private bool TrySetRoomSweepProbeDestination(int currentNodeId, RegionId currentRoomRegionId)
        {
            var maxAttempts = RoomSweepPathChecksPerTick;
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                if (!_roomSweepPlanner.TrySelectNextProbe(currentNodeId, out var probeNodeId)
                    || !_spatialPatrolGraph.TryGetNode(probeNodeId, out var probeNode))
                {
                    return false;
                }

                if (probeNodeId == currentNodeId)
                {
                    // Previous immediate self-probe rejection kept as reference:
                    // RejectRoomSweepProbeWithDiagnostic(
                    //     probeNodeId,
                    //     "SELF_PROBE",
                    //     NavigationFailureReason.None);
                    // continue;
                    BeginRoomSweepSelfProbeScan(probeNodeId, currentRoomRegionId);
                    RuntimeLog.Log(
                        RuntimeLogCategory.StalkerPatrol,
                        $"[STK_PATROL][LOCAL] " +
                        $"region={currentRoomRegionId.Value} " +
                        $"probeNode={probeNodeId} " +
                        $"seed={GetPatrolVariationDiagnosticValue()}");
                    return true;
                }

                if (!TrySpendRoomSweepPathCheck())
                    return true; // Planning continues next tick without clearing the room.

                if (!_navigation.EvaluateDestination(probeNode.Position).IsComplete)
                {
                    RejectRoomSweepProbeWithDiagnostic(probeNodeId,
                        "NO_COMPLETE_PATH", _navigation.CurrentFailureReason);
                    continue;
                }

                var result = _navigation.RequestDestination(probeNode.Position);
                if (!result.IsAccepted)
                {
                    LogRoomSweepRequestDestinationResult(result.IsAccepted);
                    RejectRoomSweepProbeWithDiagnostic(
                        probeNodeId,
                        "REQUEST_DESTINATION_REJECTED",
                        _navigation.CurrentFailureReason);
                    regionGraphFallbackReason = RegionGraphFallbackReason.NoCompleteLocalPath;
                    continue;
                }

                LogRoomSweepProbeSelected(currentNodeId, probeNodeId, probeNode.Position);
                RuntimeLog.Log(
                    RuntimeLogCategory.StalkerPatrol,
                    $"[STK_PATROL][LOCAL] " +
                    $"region={currentRoomRegionId.Value} " +
                    $"probeNode={probeNodeId} " +
                    $"seed={GetPatrolVariationDiagnosticValue()}");

                SetNavigationObjective(new StalkerNavigationObjectiveKey(
                    StalkerNavigationObjectiveKind.RoomSweepProbe,
                    probeNodeId,
                    currentRoomRegionId.Value,
                    -1));
                _blackboard.DestinationSpatialNodeId = probeNodeId;
                regionGraphFallbackReason = RegionGraphFallbackReason.None;
                LogRoomSweepRequestDestinationResult(result.IsAccepted);
                return true;
            }

            return !_roomSweepPlanner.IsExhausted;
        }

        private void BeginRoomSweepSelfProbeScan(int probeNodeId, RegionId roomRegionId)
        {
            ClearRoomSweepSelfProbeScan();

            _roomSweepSelfProbeScanActive = true;
            _roomSweepSelfProbeScanNodeId = probeNodeId;
            _roomSweepSelfProbeScanRegionId = roomRegionId;
            _roomSweepSelfProbeScanAccumulatedDegrees = 0f;

            var navAgent = GetComponent<NavMeshAgent>();
            if (navAgent != null)
            {
                _roomSweepSelfProbeScanHasAgentRotationOwnership = true;
                _roomSweepSelfProbeScanPreviousAgentUpdateRotation = navAgent.updateRotation;
                navAgent.updateRotation = false;
            }

            _navigation?.Stop();
            ClearRoomSweepDestination();
        }

        private void TickRoomSweepSelfProbeScan()
        {
            if (!_roomSweepSelfProbeScanActive)
            {
                return;
            }

            if (!ResolveCurrentRoomSweepLocation(out var currentNodeId, out var currentRegionId)
                || currentRegionId != _roomSweepSelfProbeScanRegionId
                || _roomSweepPlanner == null
                || !_roomSweepPlanner.HasActiveRegion
                || _roomSweepPlanner.CurrentRegionId != currentRegionId
                || !IsRoomSweepRoomRegion(currentRegionId)
                || _roomSweepCoverageMemory == null)
            {
                ClearRoomSweepSelfProbeScan();
                ClearRoomSweepDestination();
                return;
            }

            var navAgent = GetComponent<NavMeshAgent>();
            var deltaTime = Mathf.Max(0f, CurrentSimulationDeltaSeconds);
            UpdateRoomSweepProbeVisualCoverage(_roomSweepSelfProbeScanRegionId, _roomSweepSelfProbeScanNodeId);
            if (_roomSweepCoverageMemory.IsObserved(currentRegionId, _roomSweepSelfProbeScanNodeId))
            {
                ClearRoomSweepSelfProbeScan();
                ClearRoomSweepDestination();
                return;
            }
            var deltaDegrees = navAgent != null
                ? Mathf.Max(0f, navAgent.angularSpeed) * deltaTime
                : 0f;

            if (deltaDegrees > 0f)
            {
                var previousYaw = transform.eulerAngles.y;
                transform.Rotate(0f, deltaDegrees, 0f, Space.World);
                var currentYaw = transform.eulerAngles.y;
                var actualYawDelta = Mathf.Abs(Mathf.DeltaAngle(previousYaw, currentYaw));
                // Previous requested-angle accounting kept as reference:
                // _roomSweepSelfProbeScanAccumulatedDegrees += deltaDegrees;
                _roomSweepSelfProbeScanAccumulatedDegrees += actualYawDelta;
            }

            UpdateRoomSweepVisualCoverage(currentRegionId);
            LogRoomSweepResidualProbesOnce(currentNodeId, currentRegionId);

            if (_roomSweepCoverageMemory.IsObserved(currentRegionId, _roomSweepSelfProbeScanNodeId))
            {
                ClearRoomSweepSelfProbeScan();
                ClearRoomSweepDestination();
                return;
            }

            if (_roomSweepSelfProbeScanAccumulatedDegrees >= 360f)
            {
                _roomSweepCoverageMemory.MarkObserved(
                    currentRegionId,
                    _roomSweepSelfProbeScanNodeId);
                ClearRoomSweepSelfProbeScan();
                ClearRoomSweepDestination();
            }
        }

        private void ClearRoomSweepSelfProbeScan()
        {
            if (_roomSweepSelfProbeScanHasAgentRotationOwnership)
            {
                var navAgent = GetComponent<NavMeshAgent>();
                if (navAgent != null)
                {
                    navAgent.updateRotation = _roomSweepSelfProbeScanPreviousAgentUpdateRotation;
                }
            }

            _roomSweepSelfProbeScanActive = false;
            _roomSweepSelfProbeScanNodeId = -1;
            _roomSweepSelfProbeScanRegionId = RegionId.Invalid;
            _roomSweepSelfProbeScanAccumulatedDegrees = 0f;
            _roomSweepSelfProbeScanHasAgentRotationOwnership = false;
            _roomSweepSelfProbeScanPreviousAgentUpdateRotation = false;
        }

        private bool TrySetRoomSweepTransitDestinationWithGlobalAlternates(out NavigationRecoveryReason recoveryReason)
        {
            return TrySetRoomSweepTransitDestinationWithGlobalAlternates(
                RoomSweepGlobalObjectiveInvalidationReason.NavigationRecoveryFailed,
                out recoveryReason);
        }

        private bool TrySetRoomSweepTransitDestinationWithGlobalAlternates(
            RoomSweepGlobalObjectiveInvalidationReason invalidationReason,
            out NavigationRecoveryReason recoveryReason)
        {
            recoveryReason = NavigationRecoveryReason.None;
            if (SetRoomSweepTransitDestination())
            {
                return true;
            }

            if (regionGraphFallbackReason != RegionGraphFallbackReason.NoCompleteLocalPath)
            {
                return false;
            }

            var maxGlobalAttempts = RoomSweepPathChecksPerTick;
            for (var attempt = 0; attempt < maxGlobalAttempts; attempt++)
            {
                var objective = _roomSweepGlobalPlanner?.CurrentObjective ?? RoomSweepGlobalObjective.Invalid;
                if (!objective.TargetRoomRegionId.IsValid)
                {
                    return false;
                }

                _rejectedRoomSweepGlobalRegionIds.Add(objective.TargetRoomRegionId);
                _roomSweepGlobalPlanner?.Invalidate(invalidationReason);
                _rejectedRoomSweepTransitNodeIds.Clear();
                recoveryReason = NavigationRecoveryReason.AlternateGlobalObjective;

                if (SetRoomSweepTransitDestination())
                {
                    return true;
                }

                if (regionGraphFallbackReason != RegionGraphFallbackReason.NoCompleteLocalPath)
                {
                    return false;
                }
            }

            return true; // Keep rejected objectives and continue planning next tick.
        }

        private bool SetRoomSweepTransitDestination()
        {
            if (!ResolveCurrentRoomSweepLocation(out var currentNodeId, out var currentRegionId))
            {
                regionGraphFallbackReason = RegionGraphFallbackReason.InvalidNodeToRegionMap;
                return false;
            }

            var previousObjective =
                _roomSweepGlobalPlanner.CurrentObjective;

            if (!_roomSweepGlobalPlanner.TryGetOrCreateObjective(
                    currentRegionId,
                    _rejectedRoomSweepGlobalRegionIds,
                    out var objective))
            {
                var currentRoomResult = _roomSweepGlobalPlanner.LastInvalidationReason == RoomSweepGlobalObjectiveInvalidationReason.TargetReached
                    ? TryBeginOrContinueCurrentRoomSweep(currentNodeId, currentRegionId)
                    : RoomSweepCurrentRoomResult.NotApplicable;
                if (currentRoomResult
                    == RoomSweepCurrentRoomResult.DestinationSet)
                {
                    return true;
                }

                if (currentRoomResult
                    == RoomSweepCurrentRoomResult.RoomCleared)
                {
                    _strategicPatrolRuntime?.RecordCompletedRoomSweep(
                        currentRegionId);

                    return true;
                }

                regionGraphFallbackReason = RegionGraphFallbackReason.NoReachableRegionObjective;
                return false;
            }

            var maxAttempts = RoomSweepPathChecksPerTick;
            for (var attempt = 0; attempt < maxAttempts; attempt++)
            {
                if (!_localPatrolSelector.TrySelect(
                        currentNodeId,
                        _blackboard.PreviousSpatialNodeId,
                        objective.NextRegionId,
                        _rejectedRoomSweepTransitNodeIds,
                        TrySpendRoomSweepPathCheck,
                        out var selection,
                        out var deferred))
                {
                    if (deferred) return true;
                    regionGraphFallbackReason = RegionGraphFallbackReason.NoCompleteLocalPath;
                    return false;
                }

                var result = _navigation.RequestDestination(selection.DestinationNode.Position);
                if (!result.IsAccepted)
                {
                    LogRoomSweepRequestDestinationResult(result.IsAccepted);
                    _rejectedRoomSweepTransitNodeIds.Add(selection.DestinationNode.Id);
                    regionGraphFallbackReason = RegionGraphFallbackReason.NoCompleteLocalPath;
                    continue;
                }

                if (!previousObjective.IsValid
                    || previousObjective.TargetRoomRegionId
                        != objective.TargetRoomRegionId
                    || previousObjective.NextRegionId
                        != objective.NextRegionId)
                {
                    RuntimeLog.Log(
                        RuntimeLogCategory.StalkerPatrol,
                        $"[STK_PATROL][GLOBAL] " +
                        $"currentRegion={currentRegionId.Value} " +
                        $"targetRoom={objective.TargetRoomRegionId.Value} " +
                        $"nextRegion={objective.NextRegionId.Value} " +
                        $"seed={GetPatrolVariationDiagnosticValue()}");
                }

                SetNavigationObjective(new StalkerNavigationObjectiveKey(
                    StalkerNavigationObjectiveKind.RoomSweepTransit,
                    selection.DestinationNode.Id,
                    objective.TargetRoomRegionId.Value,
                    -1));
                _blackboard.DestinationSpatialNodeId = selection.DestinationNode.Id;
                regionGraphFallbackReason = RegionGraphFallbackReason.None;
                LogRoomSweepRequestDestinationResult(result.IsAccepted);
                return true;
            }

            return true; // Preserve remaining transit candidates for the next tick.
        }

        private void RejectRoomSweepProbeWithDiagnostic(
            int probeNodeId,
            string rejectionCategory,
            NavigationFailureReason navigationFailureReason)
        {
            if (_roomSweepPlanner == null)
            {
                return;
            }

            var rejectedProbeCountBefore = _roomSweepPlanner.RejectedProbeCount;
            var currentSpatialNodeId = -1;
            var currentRegionId = RegionId.Invalid;
            if (TryResolveNearestSpatialNode(transform.position, out currentSpatialNodeId)
                && _regionGraph != null)
            {
                _regionGraph.TryGetRegionForNode(currentSpatialNodeId, out currentRegionId);
            }

            var plannerCurrentRegionId = _roomSweepPlanner.CurrentRegionId;
            var probeAlreadyObserved = plannerCurrentRegionId.IsValid
                && _roomSweepCoverageMemory != null
                && _roomSweepCoverageMemory.IsObserved(plannerCurrentRegionId, probeNodeId);
            var rejectedProbe = _roomSweepPlanner.RejectProbe(probeNodeId);
            var rejectedProbeCountAfter = _roomSweepPlanner.RejectedProbeCount;

            #if false
            if (enableDiagnostics || rejectionCategory == "SELF_PROBE_FULL_SCAN_UNSEEN")
            {
                // UnityEngine.Debug.LogWarning(
                    "[STK ROOM SWEEP REJECT DIAG] probe-rejected "
                    + $"probeNodeId={probeNodeId} "
                    + $"rejectionCategory={rejectionCategory} "
                    + $"currentSpatialNodeId={currentSpatialNodeId} "
                    + $"currentRegionId={(currentRegionId.IsValid ? currentRegionId.Value : -1)} "
                    + $"plannerCurrentRegionId={(plannerCurrentRegionId.IsValid ? plannerCurrentRegionId.Value : -1)} "
                    + $"probeEqualsCurrent={probeNodeId == currentSpatialNodeId} "
                    + $"probeAlreadyObserved={probeAlreadyObserved} "
                    + $"rejectedProbeCountBefore={rejectedProbeCountBefore} "
                    + $"rejectProbeResult={rejectedProbe} "
                    + $"rejectedProbeCountAfter={rejectedProbeCountAfter} "
                    + $"navigationFailureReason={navigationFailureReason} "
                    + $"navigationPathStatus={(_navigation != null ? _navigation.GetPathStatus().ToString() : NavigationPathStatus.AgentUnavailable.ToString())} "
                    + $"navigationExecutionStatus={(_navigation != null ? _navigation.GetExecutionStatus().ToString() : NavigationExecutionStatus.Failed.ToString())} "
                    + $"destinationSpatialNodeId={_blackboard.DestinationSpatialNodeId} "
                    + $"position={transform.position}");
            }
            #endif
        }

        private static string GetRoomSweepNavigationRejectionCategory(NavigationFailureReason failureReason)
        {
            switch (failureReason)
            {
                case NavigationFailureReason.NoProgress:
                    return "NO_PROGRESS";
                case NavigationFailureReason.PathPartial:
                    return "PATH_PARTIAL";
                case NavigationFailureReason.PathInvalid:
                    return "PATH_INVALID";
                default:
                    return "OTHER_NAV_FAILURE";
            }
        }

        private void LogRoomSweepPlanningLocation(int currentNodeId, RegionId currentRegionId)
        {
            var isRoom = IsRoomSweepRoomRegion(currentRegionId);
            GetRoomSweepCoverageSnapshot(
                currentRegionId,
                out var coverageKnown,
                out var isCleared,
                out var observed,
                out var total,
                out var remaining);
            LogDiagnosticWarning(
                "[STK ROOM SWEEP DIAG] planning-location "
                + $"currentSpatialNodeId={currentNodeId} "
                + $"currentRegionId={currentRegionId.Value} "
                + $"worldPosition={transform.position} "
                + $"isRoom={isRoom} "
                + $"coverageKnown={coverageKnown} "
                + $"roomCleared={isCleared} "
                + $"observed={observed} total={total} remaining={remaining}");
        }

        private void LogRoomSweepCurrentRoomResult(
            int currentNodeId,
            RegionId currentRegionId,
            RoomSweepCurrentRoomResult result)
        {
            GetRoomSweepCoverageSnapshot(
                currentRegionId,
                out _,
                out _,
                out var observed,
                out var total,
                out var remaining);
            LogDiagnosticWarning(
                "[STK ROOM SWEEP DIAG] current-room-result "
                + $"currentSpatialNodeId={currentNodeId} "
                + $"currentRegionId={currentRegionId.Value} "
                + $"result={result} "
                + $"plannerCurrentRegionId={(_roomSweepPlanner != null ? _roomSweepPlanner.CurrentRegionId.Value : -1)} "
                + $"plannerHasActiveRegion={(_roomSweepPlanner != null && _roomSweepPlanner.HasActiveRegion)} "
                + $"plannerIsFullyObserved={(_roomSweepPlanner != null && _roomSweepPlanner.IsFullyObserved)} "
                + $"plannerIsExhausted={(_roomSweepPlanner != null && _roomSweepPlanner.IsExhausted)} "
                + $"rejectedProbeCount={(_roomSweepPlanner?.RejectedProbeCount ?? 0)} "
                + $"observed={observed} total={total} remaining={remaining}");
        }

        private void LogRoomSweepResidualProbesOnce(int currentNodeId, RegionId currentRegionId)
        {
            if (_roomSweepPlanner == null
                || _roomSweepCoverageMemory == null
                || _spatialPatrolGraph == null
                || visionSensor == null
                || !_roomSweepPlanner.HasActiveRegion
                || _roomSweepPlanner.CurrentRegionId != currentRegionId
                || _roomSweepCoverageMemory.IsRegionCleared(currentRegionId))
            {
                return;
            }

            GetRoomSweepCoverageSnapshot(
                currentRegionId,
                out var coverageKnown,
                out _,
                out var observed,
                out var total,
                out var remaining);
            if (!coverageKnown
                || remaining <= 0
                || remaining > 50
                || _roomSweepResidualDiagLoggedRegionIds.Contains(currentRegionId.Value)
                || !_roomSweepCoverageMemory.TryGetUnobservedProbeNodeIds(currentRegionId, out var nodeIds))
            {
                return;
            }

            _roomSweepResidualDiagLoggedRegionIds.Add(currentRegionId.Value);
            var stalkerPosition = transform.position;
            LogDiagnosticWarning(
                "[STK ROOM SWEEP RESIDUAL DIAG] summary "
                + $"currentSpatialNodeId={currentNodeId} "
                + $"regionId={currentRegionId.Value} "
                + $"observed={observed} "
                + $"total={total} "
                + $"remaining={remaining} "
                + $"residualNodeCount={nodeIds.Count}");

            for (var i = 0; i < nodeIds.Count; i++)
            {
                var nodeId = nodeIds[i];
                if (!_spatialPatrolGraph.TryGetNode(nodeId, out var node))
                {
                    continue;
                }

                var observationPoint = visionSensor.GetObservationPointForGroundPoint(node.Position);
                var canSeePoint = visionSensor.CanSeePoint(observationPoint);
                LogDiagnosticWarning(
                    "[STK ROOM SWEEP RESIDUAL DIAG] probe "
                    + $"regionId={currentRegionId.Value} "
                    + $"spatialNodeId={nodeId} "
                    + $"worldPosition={node.Position} "
                    + $"groundProbePosition={node.Position} "
                    + $"observationPoint={observationPoint} "
                    + $"stalkerWorldPosition={stalkerPosition} "
                    + $"distanceFromStalker={Vector3.Distance(stalkerPosition, node.Position)} "
                    + $"deltaY={node.Position.y - stalkerPosition.y} "
                    + $"canSeePoint={canSeePoint}");
            }
        }

        private string GetPatrolVariationDiagnosticValue()
        {
            return _hasPatrolVariationSeed
                ? _patrolVariationSeed.ToString()
                : "LEGACY";
        }

        private void LogRoomSweepProbeSelected(int currentNodeId, int probeNodeId, Vector3 probePosition)
        {
            LogDiagnosticWarning(
                "[STK ROOM SWEEP DIAG] probe-selected "
                + $"currentSpatialNodeId={currentNodeId} "
                + $"selectedProbeNodeId={probeNodeId} "
                + $"selectedEqualsCurrent={probeNodeId == currentNodeId} "
                + $"selectedProbeWorldPosition={probePosition} "
                + $"distanceFromStalker={Vector3.Distance(transform.position, probePosition)}");
        }

        private void LogRoomSweepRequestDestinationResult(bool accepted)
        {
            var hasActiveDestination = _navigation != null && _navigation.HasActiveDestination;
            var hasArrived = hasActiveDestination && _navigation.HasArrived();
            LogDiagnosticWarning(
                "[STK ROOM SWEEP DIAG] request-destination-result "
                + $"accepted={accepted} "
                + $"destinationSpatialNodeId={_blackboard.DestinationSpatialNodeId} "
                + $"objectiveKind={_navigationObjectiveKey.Kind} "
                + $"hasActiveDestination={hasActiveDestination} "
                + $"hasArrived={hasArrived}");
        }

        private void LogRoomSweepDestinationReached(int destinationNodeId)
        {
            var resolvedCurrentNodeId = -1;
            var currentRegionId = RegionId.Invalid;
            if (TryResolveNearestSpatialNode(transform.position, out resolvedCurrentNodeId)
                && _regionGraph != null)
            {
                _regionGraph.TryGetRegionForNode(resolvedCurrentNodeId, out currentRegionId);
            }

            LogDiagnosticWarning(
                "[STK ROOM SWEEP DIAG] destination-reached "
                + $"objectiveKind={_navigationObjectiveKey.Kind} "
                + $"destinationNodeId={destinationNodeId} "
                + $"resolvedCurrentNodeId={resolvedCurrentNodeId} "
                + $"currentRegionId={currentRegionId.Value}");
        }

        private void GetRoomSweepCoverageSnapshot(
            RegionId regionId,
            out bool coverageKnown,
            out bool isCleared,
            out int observed,
            out int total,
            out int remaining)
        {
            observed = _roomSweepCoverageMemory?.GetObservedCount(regionId) ?? 0;
            total = _roomSweepCoverageMemory?.GetTotalProbeCount(regionId) ?? 0;
            remaining = _roomSweepCoverageMemory?.GetRemainingProbeCount(regionId) ?? 0;
            isCleared = _roomSweepCoverageMemory != null && _roomSweepCoverageMemory.IsRegionCleared(regionId);
            coverageKnown = observed > 0 || total > 0 || remaining > 0 || isCleared;
        }

        private void MarkRoomSweepDestinationReached()
        {
            var destinationNodeId = _blackboard.DestinationSpatialNodeId;
            bool reachedRoomProbe = _navigationObjectiveKey.Kind == StalkerNavigationObjectiveKind.RoomSweepProbe;
            if (destinationNodeId < 0)
            {
                return;
            }

            LogRoomSweepDestinationReached(destinationNodeId);
            _blackboard.PreviousSpatialNodeId = _blackboard.CurrentSpatialNodeId;
            _blackboard.CurrentSpatialNodeId = destinationNodeId;
            _blackboard.DestinationSpatialNodeId = -1;
            _coverageMemory?.RecordPhysicalNodeArrival(destinationNodeId, CurrentSimulationTimeSeconds);
            ResetRoomSweepProbeFailureAnchor();
            if (_regionGraph != null && _regionGraph.TryGetRegionForNode(destinationNodeId, out var regionId))
            {
                UpdateCurrentRegion(regionId);
            }

            ClearNavigationObjective();
            if (reachedRoomProbe && _regionGraph != null
                && _regionGraph.TryGetRegionForNode(destinationNodeId, out var probeRegion)
                && _roomSweepCoverageMemory != null)
            {
                UpdateRoomSweepProbeVisualCoverage(probeRegion, destinationNodeId);
                if (!_roomSweepCoverageMemory.IsObserved(probeRegion, destinationNodeId))
                    BeginRoomSweepSelfProbeScan(destinationNodeId, probeRegion);
            }
        }

        private void ClearRoomSweepDestination()
        {
            _blackboard.DestinationSpatialNodeId = -1;
            ClearNavigationObjective();
        }

        private void ActivateRoomSweepPatrolFallback()
        {
            if (!UseFloodedPurgePatrol && regionGraphFallbackReason == RegionGraphFallbackReason.None)
            {
                regionGraphFallbackReason = RegionGraphFallbackReason.MalformedRegionGraph;
            }

            _roomSweepGlobalPlanner?.Invalidate(
                RoomSweepGlobalObjectiveInvalidationReason.NavigationRecoveryFailed);
            _rejectedRoomSweepTransitNodeIds.Clear();
            _navigation?.Stop();
            ClearRoomSweepDestination();
            _rejectedRoomSweepGlobalRegionIds.Clear();

            if (CurrentSimulationTimeSeconds < _nextRoomSweepFallbackAttemptSeconds)
                return;

            _roomSweepPlanningDeferred = false;
            var destinationSet = TrySetRoomSweepLocalFallbackDestination();
            if (_roomSweepPlanningDeferred) return;

            _nextRoomSweepFallbackAttemptSeconds = CurrentSimulationTimeSeconds + (UseFloodedPurgePatrol ? 0f : 2.5f);
            if (!destinationSet)
                _rejectedRoomSweepFallbackNodeIds.Clear();
        }

        private bool TrySpendRoomSweepPathCheck()
        {
            if (_roomSweepPathBudgetSeconds != _currentSimulationSeconds)
            {
                _roomSweepPathBudgetSeconds = _currentSimulationSeconds;
                _roomSweepPathChecksRemaining = RoomSweepPathChecksPerTick;
            }
            if (_roomSweepPathChecksRemaining <= 0) return false;
            _roomSweepPathChecksRemaining--;
            return true;
        }

        private bool TrySetRoomSweepLocalFallbackDestination()
        {
            if (_patrolZone == RegionSemanticZone.Unknown
                || _regionGraph == null
                || !EnsureSpatialGraphBuilt()
                || !CanUseNavigation())
            {
                return false;
            }

            SpatialNode bestNode = null;
            var bestRegionId = RegionId.Invalid;
            if (_roomSweepFallbackCandidates == null)
            {
                _roomSweepFallbackCandidates = new List<SpatialNode>();
                var origin = transform.position;
                foreach (var node in _spatialPatrolGraph.Nodes)
                    if ((node.Position - origin).sqrMagnitude >= 1f
                        && !_rejectedRoomSweepFallbackNodeIds.Contains(node.Id)
                        && IsRoomSweepFallbackNodeInZone(node.Id, out _))
                        _roomSweepFallbackCandidates.Add(node);
                _roomSweepFallbackCandidates.Sort((left, right) =>
                {
                    if (UseFloodedPurgePatrol)
                    {
                        bool leftRoom = IsFloodedPatrolRoom(left.Id);
                        bool rightRoom = IsFloodedPatrolRoom(right.Id);
                        if (leftRoom != rightRoom) return leftRoom ? 1 : -1;
                        var currentSector = FloodedPatrolSector(origin);
                        bool leftLocal = FloodedPatrolSector(left.Position) == currentSector;
                        bool rightLocal = FloodedPatrolSector(right.Position) == currentSector;
                        if (leftLocal != rightLocal) return leftLocal ? 1 : -1;
                        bool leftShort = (left.Position - origin).sqrMagnitude < 64f;
                        bool rightShort = (right.Position - origin).sqrMagnitude < 64f;
                        if (leftShort != rightShort) return leftShort ? 1 : -1;
                        int visits = FloodedPatrolLastVisit(left.Position)
                            .CompareTo(FloodedPatrolLastVisit(right.Position));
                        if (visits != 0) return visits;
                    }

                    var comparison = (left.Position - origin).sqrMagnitude.CompareTo(
                        (right.Position - origin).sqrMagnitude);
                    return comparison != 0 ? comparison : left.Id.CompareTo(right.Id);
                });
                _roomSweepFallbackCandidateIndex = 0;
            }

            while (_roomSweepFallbackCandidateIndex < _roomSweepFallbackCandidates.Count)
            {
                if (!TrySpendRoomSweepPathCheck())
                {
                    _roomSweepPlanningDeferred = true;
                    return false;
                }
                var node = _roomSweepFallbackCandidates[_roomSweepFallbackCandidateIndex++];
                if (!IsRoomSweepFallbackNodeInZone(node.Id, out var regionId)
                    || !_navigation.EvaluateDestination(node.Position, out var path).IsComplete
                    || (!UseFloodedPurgePatrol && !IsRoomSweepFallbackPathInZone(path)))
                {
                    _rejectedRoomSweepFallbackNodeIds.Add(node.Id);
                    continue;
                }
                bestNode = node;
                bestRegionId = regionId;
                break;
            }
            _roomSweepFallbackCandidates = null;

            if (bestNode == null
                || !_navigation.RequestDestination(bestNode.Position).IsAccepted)
            {
                return false;
            }

            _roomSweepFallbackNodeId = bestNode.Id;
            _blackboard.DestinationSpatialNodeId = bestNode.Id;
            SetNavigationObjective(new StalkerNavigationObjectiveKey(
                StalkerNavigationObjectiveKind.RoomSweepTransit,
                bestNode.Id, bestRegionId.Value, -1));
            _navigation.RecordRecoveryReason(
                NavigationRecoveryReason.AlternateLocalCandidate);
            RuntimeLog.Log(RuntimeLogCategory.StalkerPatrol,
                $"[STK_PATROL][FALLBACK_NODE] node={bestNode.Id} zone={_patrolZone}");
            return true;
        }

        private bool IsFloodedPatrolRoom(int nodeId) =>
            _regionGraph.TryGetNodeSemanticMetadata(nodeId, out var metadata)
            && metadata.Kind == RegionSemanticKind.Room;

        private bool IsRoomSweepFallbackNodeInZone(int nodeId, out RegionId regionId)
        {
            regionId = RegionId.Invalid;
            return _regionGraph != null
                && _patrolZone != RegionSemanticZone.Unknown
                && _regionGraph.TryGetRegionForNode(nodeId, out regionId)
                && _regionGraph.IsRegionEnabled(regionId)
                && _regionGraph.TryGetRegionSemanticMetadata(regionId, out var metadata)
                && metadata.Zone == _patrolZone;
        }

        private bool IsRoomSweepFallbackPathInZone(NavMeshPath path)
        {
            var corners = path.corners;
            if (corners == null || corners.Length == 0)
            {
                return false;
            }

            bool enteredPatrolZone = false;
            for (var i = 0; i < corners.Length - 1; i++)
            {
                var samples = Mathf.Max(1, Mathf.CeilToInt(
                    Vector3.Distance(corners[i], corners[i + 1])
                    / TopologyPathSegmentSampleSpacing));
                for (var j = 0; j <= samples; j++)
                {
                    var point = Vector3.Lerp(corners[i], corners[i + 1],
                        (float)j / samples);
                    if (!TryResolveNearestSpatialNode(point, out var nodeId)
                        || !_regionGraph.TryGetNodeSemanticMetadata(
                            nodeId, out var metadata))
                    {
                        return false;
                    }
                    if (metadata.Zone == _patrolZone) enteredPatrolZone = true;
                    // Recovery can return from an isolated start, but cannot leave the zone or cross another gameplay zone.
                    else if (enteredPatrolZone || metadata.Zone != RegionSemanticZone.Isolated) return false;
                }
            }

            return corners.Length > 1 && enteredPatrolZone;
        }

        private void ResetRoomSweepFallbackState()
        {
            _roomSweepFallbackNodeId = -1;
            _roomSweepFallbackCandidates = null;
            _rejectedRoomSweepFallbackNodeIds.Clear();
            regionGraphFallbackReason = RegionGraphFallbackReason.None;
            _rejectedRoomSweepTransitNodeIds.Clear();
            _rejectedRoomSweepGlobalRegionIds.Clear();
        }

        private bool ResolveCurrentRoomSweepLocation(out int currentNodeId, out RegionId currentRegionId)
        {
            currentNodeId = -1;
            currentRegionId = RegionId.Invalid;
            if (!TryResolveNearestSpatialNode(transform.position, out currentNodeId)
                || _regionGraph == null
                || !_regionGraph.TryGetRegionForNode(currentNodeId, out currentRegionId))
            {
                return false;
            }

            _blackboard.CurrentSpatialNodeId = currentNodeId;
            UpdateCurrentRegion(currentRegionId);
            return true;
        }

        private bool IsRoomSweepRoomRegion(RegionId regionId)
        {
            return _regionGraph != null
                && _regionGraph.TryGetRegionSemanticMetadata(regionId, out var metadata)
                && metadata.Kind == RegionSemanticKind.Room
                && (_patrolZone == RegionSemanticZone.Unknown || metadata.Zone == _patrolZone);
        }

        private void UpdateRoomSweepVisualCoverage(RegionId roomRegionId)
        {
            if (visionSensor == null
                || _regionGraph == null
                || _spatialPatrolGraph == null
                || !_regionGraph.TryGetSpatialNodeIdsForRegion(roomRegionId, out var nodeIds))
            {
                return;
            }

            // Continue the room scan on later ticks instead of raycasting every probe at once.
            for (var i = 0; i < Mathf.Min(32, nodeIds.Count); i++)
            {
                _roomSweepVisualCoverageCursor %= nodeIds.Count;
                var nodeId = nodeIds[_roomSweepVisualCoverageCursor++];

                UpdateRoomSweepProbeVisualCoverage(roomRegionId, nodeId);
            }
        }

        private void UpdateRoomSweepProbeVisualCoverage(RegionId regionId, int nodeId)
        {
            if (visionSensor == null || _roomSweepCoverageMemory == null || _spatialPatrolGraph == null
                || _roomSweepCoverageMemory.IsObserved(regionId, nodeId)
                || !_spatialPatrolGraph.TryGetNode(nodeId, out var node)) return;
            if (visionSensor.CanSeePoint(visionSensor.GetObservationPointForGroundPoint(node.Position)))
                _roomSweepCoverageMemory.MarkObserved(regionId, nodeId);
        }

        private bool TryResolveNearestSpatialNode(Vector3 worldPosition, out int nodeId)
        {
            nodeId = -1;
            if (!EnsureSpatialGraphBuilt())
            {
                return false;
            }

            return _spatialPatrolGraph.TryResolveNearestNode(worldPosition, out nodeId);
        }

        private void UpdateCurrentRegion(RegionId nextRegionId)
        {
            if (!nextRegionId.IsValid || _currentRegionId == nextRegionId)
            {
                return;
            }

            if (_currentRegionId.IsValid)
            {
                _previousRegionId = _currentRegionId;
            }

            _currentRegionId = nextRegionId;
        }

        private bool HasCompletePathTo(Vector3 destination)
        {
            return _navigation != null && _navigation.EvaluateDestination(destination).IsComplete;
        }

        private NavigationEvaluationStatus EvaluateSearchPath(Vector3 destination)
        {
            return _navigation != null
                ? _navigation.EvaluateDestination(destination).Status
                : NavigationEvaluationStatus.AgentUnavailable;
        }

        private void InitializeNavigation()
        {
            if (_navigation == null)
            {
                _navigation = new StalkerNavigationController(GetComponent<NavMeshAgent>());
            }
        }

        public void SetNavigationPathSafetyValidator(Func<Vector3[], bool> validator)
        {
            InitializeNavigation();
            _navigation.SetPathSafetyValidator(validator);
        }

        public void SetAuthoritativeLocomotion(bool enabled)
        {
            InitializeNavigation();
            _navigation.SetAuthoritativeLocomotion(enabled);
        }

        public bool HasAuthoritativeLocomotion =>
            _navigation != null && _navigation.HasAuthoritativeLocomotion;

        public float AuthoritativeMoveSpeed =>
            _navigation != null ? _navigation.AuthoritativeMoveSpeed : 0f;

        public void TickAuthoritativeLocomotion(float deltaSeconds)
        {
            if (EchoProtocol.Salvage.SalvageSite.IsActive && _worldInteractionDriver.HasActiveInteraction)
                deltaSeconds = 0f;
            _navigation?.TickAuthoritativeLocomotion(deltaSeconds);
        }

        private void InitializeHidingInvestigation()
        {
            if (_hidingInvestigation == null)
            {
                _hidingInvestigation =
                    new StalkerHidingInvestigation(
                        _hideSpotMemory,
                        _hideSpotAdapter);
            }
        }

        private void ApplyMovementSpeedForCurrentState()
        {
            var agent = GetComponent<NavMeshAgent>();
            if (agent == null)
            {
                return;
            }

            var rushingToHeardNoiseOrigin =
                currentState == StalkerState.SEARCH
                && _searchContext != null
                && _searchContext.Source == StalkerSearchSource.HeardNoise
                && _navigationObjectiveKey.Kind
                    == StalkerNavigationObjectiveKind.SearchOriginLkp;

            agent.speed =
                currentState == StalkerState.CHASE
                || currentState == StalkerState.ATTACK
                || (rushingToHeardNoiseOrigin && (!_purgeControlled || _purgeHunting))
                    ? GetChaseSpeed()
                    : Mathf.Max(0f, _purgeControlled
                        ? _purgePatrolSpeed
                        : _hasRemoteFixedSpeeds
                            ? _remoteFixedPatrolSpeed
                            : patrolSpeed);
        }

        private void LogDiagnosticWarning(string message)
        {
            if (enableDiagnostics)
            {
                // UnityEngine.Debug.LogWarning(message);
            }
        }

        private void LogDiagnostic(string message)
        {
            if (enableDiagnostics
                && RuntimeLog.IsEnabled(
                    RuntimeLogCategory.StalkerDiagnostics))
            {
                RuntimeLog.Log(
                    RuntimeLogCategory.StalkerDiagnostics,
                    message);
            }
        }

        private bool CanUseNavigation()
        {
            return _navigation != null && _navigation.IsUsable;
        }

        private void FaceWorldInteractionBlocker(
            Component blocker,
            bool immediate)
        {
            if (blocker == null)
            {
                return;
            }

            var targetPosition =
                blocker is NetworkSlidingDoor door
                    ? door.TraversalBlockerCenter
                    : blocker.transform.position;

            var direction =
                targetPosition - transform.position;

            direction.y = 0f;

            if (direction.sqrMagnitude <= 0.0001f)
            {
                return;
            }

            var targetRotation =
                Quaternion.LookRotation(
                    direction.normalized,
                    Vector3.up);

            transform.rotation =
                immediate
                    ? targetRotation
                    : Quaternion.RotateTowards(
                        transform.rotation,
                        targetRotation,
                        worldInteractionTurnSpeedDegrees
                            * CurrentSimulationDeltaSeconds);
        }

        private bool TryBeginWorldInteractionForCurrentNavigation(NavigationFailureReason failureReason)
        {
            if (_worldInteractionDriver.HasActiveInteraction
                || !_navigationObjectiveKey.IsValid
                || !IsLocomotionState()
                || !CanRunWorldInteractionAuthority())
            {
                return false;
            }

            if (failureReason != NavigationFailureReason.DoorBlocked
                && !IsNavigationExecutionRetryableFailure(failureReason))
            {
                return false;
            }

            if (!TryFindCurrentWorldInteractionBlocker(out var blocker))
            {
                return false;
            }

            var result = _worldInteractionDriver.TryBegin(
                blocker,
                _navigationObjectiveKey,
                currentState,
                true,
                RemoteFixedBalanceSnapshot.GameplayValue("stalkerDoorBreakSeconds", stalkerDoorBreakDurationSeconds));

            if (result == StalkerWorldInteractionStartResult.NotHandled
                || result == StalkerWorldInteractionStartResult.AuthorityRejected)
            {
                return false;
            }

            LogDiagnostic(
                $"[STK WORLD INTERACTION DIAG] blocker-detected result={result} " +
                $"kind={_worldInteractionDriver.CurrentKind} " +
                $"blocker={blocker.name} objectiveKind={_navigationObjectiveKey.Kind} " +
                $"destinationNode={_blackboard.DestinationSpatialNodeId}");

            _navigation?.Stop();

            FaceWorldInteractionBlocker(
                blocker,
                immediate: true);

            if (result == StalkerWorldInteractionStartResult.Completed)
            {
                ResumeCurrentNavigationObjectiveAfterWorldInteraction(
                    "immediate-complete");
            }

            return true;
        }

        private bool TickWorldInteraction()
        {
            if (!_worldInteractionDriver.HasActiveInteraction)
            {
                return false;
            }

            if (!IsLocomotionState()
                || !_navigationObjectiveKey.Equals(_worldInteractionDriver.ObjectiveKey)
                || currentState != _worldInteractionDriver.State)
            {
                CancelWorldInteraction("objective-or-state-changed");
                return false;
            }

            FaceWorldInteractionBlocker(
                _worldInteractionDriver.CurrentBlocker,
                immediate: false);

            if (!_worldInteractionDriver.Tick(
                    CurrentSimulationDeltaSeconds,
                    CanRunWorldInteractionAuthority(),
                    out var completed))
            {
                LogDiagnostic(
                    $"[STK WORLD INTERACTION DIAG] cancelled kind={_worldInteractionDriver.CurrentKind} " +
                    $"reason=driver-cancelled objectiveKind={_navigationObjectiveKey.Kind}");
                return false;
            }

            if (!completed)
            {
                return true;
            }

            ResumeCurrentNavigationObjectiveAfterWorldInteraction("completed");
            return true;
        }

        private void CancelWorldInteraction(string reason)
        {
            if (!_worldInteractionDriver.HasActiveInteraction)
            {
                return;
            }

            var kind = _worldInteractionDriver.CurrentKind;
            _worldInteractionDriver.Cancel();
            LogDiagnostic(
                $"[STK WORLD INTERACTION DIAG] cancelled kind={kind} reason={reason}");
        }

        private void ResumeCurrentNavigationObjectiveAfterWorldInteraction(string reason)
        {
            LogDiagnostic(
                $"[STK WORLD INTERACTION DIAG] resume-same-objective reason={reason} " +
                $"objectiveKind={_navigationObjectiveKey.Kind} destinationNode={_blackboard.DestinationSpatialNodeId}");

            if (!TryGetCurrentNavigationRecoveryDestination(out var destination))
            {
                return;
            }

            _navigation?.RequestDestination(destination, NavigationRequestIntent.NewGoal);
        }

        private bool TryFindCurrentWorldInteractionBlocker(
            out Component blocker)
        {
            blocker = null;

            var origin =
                transform.position
                + Vector3.up * 0.8f;

            if (!TryGetCurrentWorldInteractionDirection(
                    origin,
                    out var direction,
                    out var maxDistance))
            {
                return false;
            }

            //
            // The interaction probe must be at least as wide as
            // the NavMeshAgent itself.
            //
            // Current prefab:
            // Agent radius = 0.5
            // Old probe     = 0.35
            //
            // A smaller probe can miss a door that still physically
            // blocks the Agent's body.
            //
            var probeRadius =
                Mathf.Max(
                    0.01f,
                    worldInteractionProbeRadius);

            var agent =
                GetComponent<NavMeshAgent>();

            if (agent != null)
            {
                probeRadius =
                    Mathf.Max(
                        probeRadius,
                        agent.radius + 0.05f);
            }

            var hits =
                Physics.SphereCastAll(
                    origin,
                    probeRadius,
                    direction,
                    maxDistance,
                    ~0,
                    QueryTriggerInteraction.Ignore);

            System.Array.Sort(
                hits,
                (a, b) =>
                    a.distance.CompareTo(
                        b.distance));

            for (var i = 0;
                 i < hits.Length;
                 i++)
            {
                var hitCollider =
                    hits[i].collider;

                if (hitCollider == null
                    || hitCollider.transform == transform
                    || hitCollider.transform.IsChildOf(
                        transform))
                {
                    continue;
                }

                var jammer =
                    hitCollider.GetComponentInParent<
                        NetworkDoorJammer>();

                if (jammer != null
                    && jammer.IsActive)
                {
                    blocker = jammer;
                    return true;
                }

                var door =
                    hitCollider.GetComponentInParent<
                        NetworkSlidingDoor>();

                if (door != null
                    && door.BlocksTraversal)
                {
                    if (door.HasActiveJammer
                        && door.TryGetActiveJammer(
                            out var doorJammer))
                    {
                        blocker = doorJammer;
                        return true;
                    }

                    blocker = door;
                    return true;
                }

                //
                // A real solid environment collider before the door
                // occludes it. Do not allow the Stalker to Punch a
                // door through a wall.
                //
                return false;
            }

            return false;
        }

        private bool TryGetCurrentWorldInteractionDirection(
            Vector3 origin,
            out Vector3 direction,
            out float maxDistance)
        {
            direction = default;
            maxDistance = 0f;
            if (_navigation != null
                && _navigation.TryGetCurrentPathCorners(out var corners)
                && corners != null
                && corners.Length >= 2)
            {
                direction = corners[1] - origin;
            }
            else if (_navigation != null && _navigation.TryGetActiveDestination(out var destination))
            {
                direction = destination - origin;
            }
            else if (TryGetCurrentNavigationRecoveryDestination(out var recoveryDestination))
            {
                direction = recoveryDestination - origin;
            }
            else
            {
                return false;
            }

            //
            // World-interaction detection is horizontal.
            //
            // The cast origin is approximately chest height while
            // NavMesh path corners are usually on the floor.
            // Keeping that vertical delta makes the SphereCast point
            // downward and can cause it to hit the floor before the door.
            //
            direction.y = 0f;

            var distance =
                direction.magnitude;

            if (distance <= Mathf.Epsilon)
            {
                return false;
            }

            direction /=
                distance;

            maxDistance =
                Mathf.Min(
                    distance,
                    Mathf.Max(
                        0.1f,
                        worldInteractionDistance));

            return true;
        }

        private bool CanRunWorldInteractionAuthority()
        {
            var networkObject = GetComponent<NetworkObject>();
            return networkObject == null || !networkObject.IsValid || networkObject.HasStateAuthority;
        }
    }
}
