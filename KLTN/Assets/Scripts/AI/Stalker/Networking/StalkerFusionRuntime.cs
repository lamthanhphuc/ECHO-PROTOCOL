using System;
using System.Collections.Generic;
using System.Linq;
using EchoProtocol.AI.AED;
using EchoProtocol.AI.Common;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.AI.Listener.Noise;
using EchoProtocol.AI.Listener.Perception;
using EchoProtocol.AI.Stalker.Presentation;
using EchoProtocol.AI.Stalker.Special;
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
namespace EchoProtocol.AI.Stalker.Networking
{
    using Debug = UnityEngine.Debug;

    [DefaultExecutionOrder(-1000)]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(StalkerController))]
    [RequireComponent(typeof(StalkerVisionSensor))]
    [RequireComponent(typeof(StalkerSpecialEncounterRuntime))]
    public sealed partial class StalkerFusionRuntime : NetworkBehaviour
    {
        [SerializeField] private StalkerController controller;
        [SerializeField] private StalkerVisionSensor visionSensor;
        [SerializeField] private StalkerSpecialEncounterRuntime specialEncounterRuntime;
        [SerializeField] private FusionPlayerLifecycle lifecycle;
        [SerializeField, Min(0)] private int patrolNearOptimalHopSlack = 1;

        [Header("Authoritative Hearing")]
        [SerializeField] private Transform hearingOrigin;
        [SerializeField] private LayerMask acousticBlockerMask = ~0;

        // Radius-based hearing keeps this serialized for legacy policy compatibility.
        [SerializeField, HideInInspector, Min(0f)]
        private double hearingThreshold = 0.1d;

        [SerializeField, Range(0.5f, 2f)]
        private float hearingRangeMultiplier = 1.25f;

        [SerializeField, Min(0f)]
        private float coreCarrierPursuitDelaySeconds = 15f;

        private bool _objectiveInvestigationEnabled = true;
        private bool _flashlightReactionEnabled = true;
        private uint _aedv2AppliedRevision;
        public int V02AppliedRevision { get; private set; }
        [Networked] public int V02ConsumerRevision { get; private set; }
        [Networked] public NetworkString<_64> V02ConsumerFingerprint { get; private set; }
        [Networked] public NetworkString<_64> V02ConsumerMatchId { get; private set; }
        [Networked, Capacity(6)] private NetworkArray<double> V02ConsumerValues => default;
        public bool TryReadReplicatedV02ConsumerValue(AEDV02Key key, out double value)
        {
            value = 0;
            if (Object == null || !Object.IsValid || V02ConsumerRevision <= 0 || (int)key < 0 || (int)key >= 6) return false;
            value = V02ConsumerValues[(int)key];
            return AEDV02PilotPolicy.Finite(value);
        }
        public bool HasActiveSpecialEncounter => specialEncounterRuntime != null && specialEncounterRuntime.IsActive;
        public bool TryReadV02DoorBlock(out string id)
        {
            id = string.Empty;
            if (controller == null || Object == null || !Object.IsValid || !Object.HasStateAuthority ||
                controller.CurrentWorldInteractionKind != StalkerWorldInteractionKind.BreakingDoor ||
                !(controller.CurrentWorldInteractionBlocker is NetworkSlidingDoor door) || !door.DoorBlocksTraversal ||
                door.CurrentState != NetworkDoorState.Closed || door.HasActiveJammer ||
                door.Object == null || !door.Object.IsValid || !door.Object.HasStateAuthority || door.Runner != Runner) return false;
            id = AEDV02SceneSource.MarkerId(door.transform);
            return true;
        }

        public bool TryReadV02JammerBlock(out string id, out double progress)
        {
            id = string.Empty; progress = 0;
            if (controller == null || Object == null || !Object.IsValid || !Object.HasStateAuthority ||
                controller.CurrentWorldInteractionKind != StalkerWorldInteractionKind.BreakingJammer ||
                !(controller.CurrentWorldInteractionBlocker is NetworkDoorJammer jammer) || !jammer.IsActive ||
                jammer.Object == null || !jammer.Object.IsValid) return false;
            id = jammer.Object.Id.ToString(); progress = controller.WorldInteractionProgress01; return true;
        }
        public bool TryReadV02NoiseDiversion(out string noiseId, out Vector3 destination)
        {
            noiseId = string.Empty; destination = default;
            return controller != null && Object != null && Object.IsValid && Object.HasStateAuthority &&
                controller.TryReadV02NoiseDiversion(out noiseId, out destination);
        }
        public bool IsV02SafeForApply => controller != null && controller.CurrentState is StalkerState.PATROL or StalkerState.SEARCH
            && !controller.SpecialEncounterOverrideActive && !controller.HasActiveHideSpotInvestigation;
        public bool TryReadV02ConsumerValue(AEDV02Key key, out double value)
        {
            value = 0;
            if (controller == null) return false;
            switch (key)
            {
                case AEDV02Key.DetectionAcquireSeconds: value = controller.AppliedDetectionAcquireSeconds; return true;
                case AEDV02Key.PostChaseCooldownSeconds: value = controller.AppliedPostChaseCooldownSeconds; return true;
                case AEDV02Key.HearingMultiplier: value = hearingRangeMultiplier; return true;
                case AEDV02Key.SearchSeconds: value = controller.AppliedSearchDuration; return true;
                case AEDV02Key.ChaseSpeed: value = controller.AppliedChaseSpeed; return true;
                case AEDV02Key.SpecialCooldownSeconds:
                    if (specialEncounterRuntime == null) return false;
                    value = specialEncounterRuntime.AppliedCooldownSeconds; return true;
                default: return false;
            }
        }
        public bool ApplyV02AtSafeWindow(Guid matchId)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority || !IsV02SafeForApply ||
                MatchAuthorityRuntime.Instance?.MatchId != matchId || !AEDv2Authority.TryGetV02(matchId, out _, out var revision)) return false;
            ApplyMatchDifficulty(); return V02AppliedRevision == revision;
        }
        internal void RefreshAutomaticV02AfterTakeover()
        {
            if (Object != null && Object.IsValid && Object.HasStateAuthority)
                ApplyMatchDifficulty();
        }
        private bool _aedv2Applied;
        private bool _aedv2CorePressureEnabled = true;

        [SerializeField, Range(0.01f, 0.99f)]
        private float closedDoorMultiplier = 0.5f;

        [SerializeField, Range(0.01f, 0.99f)]
        private float wallMultiplier = 0.25f;

        [Header("Runtime Diagnostics")]
        [SerializeField, Min(0.1f)]
        private float hearingDiagnosticIntervalSeconds = 0.5f;

        [Header("Authoritative Combat")]
        [SerializeField, Min(1)]
        [Tooltip("Damage for the legacy NetworkPlayerHealth fallback. NetworkPlayerLifeState uses the catch flow instead.")]
        private int attackDamage = 25;
        [SerializeField, Min(0.1f)] private float maximumDamageDistance = 2f;
        [SerializeField] private bool catchEndsInDeath;
        [SerializeField, Min(0.2f)] private float jumpscareSeconds = 2f;
        [SerializeField, Min(0f)] private float catchCooldownSeconds = 2f;
        [Networked] private TickTimer CatchCooldown { get; set; }

        public bool TryCatchPlayer(NetworkPlayerLifeState player)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority
                || controller == null || controller.CurrentState != StalkerState.ATTACK
                || !CatchCooldown.ExpiredOrNotRunning(Runner) || player == null)
                return false;
            if (AlienHuntMission.Instance && NetworkMatchState.Instance != null)
            {
                var purge = NetworkMatchState.Instance;
                if (purge.IsEnded || purge.PurgeMood == PurgeBossMood.Warning || purge.PurgeMood == PurgeBossMood.Staggered || purge.PurgeUvContact) return false;
            }
            if (!player.TryCatchAuthoritative(Object, maximumDamageDistance, jumpscareSeconds, catchEndsInDeath))
                return false;
            CatchCooldown = TickTimer.CreateFromSeconds(Runner, Mathf.Max(jumpscareSeconds, catchCooldownSeconds));
            AttackSequence++;
            if(AlienHuntMission.Instance) NetworkMatchState.Instance?.PacifyPurgeBoss();
            return true;
        }

        [Networked, OnChangedRender(nameof(ApplyReplicatedPresentation))]
        public StalkerState ReplicatedState { get; private set; }

        [Networked, OnChangedRender(nameof(ApplyReplicatedPresentation))]
        public PlayerRef TargetPlayer { get; private set; }

        [Networked, OnChangedRender(nameof(ApplyReplicatedPresentation))]
        public uint AttackSequence { get; private set; }

        private readonly StalkerFusionTargetFrameBuilder _frameBuilder = new StalkerFusionTargetFrameBuilder();
        private readonly StalkerTelemetryAdapter _telemetryAdapter = new StalkerTelemetryAdapter();
        private readonly List<StalkerPerceptionTargetSnapshot> _perceptionSnapshots =
            new List<StalkerPerceptionTargetSnapshot>();
        private readonly List<StalkerTargetStatus> _targetStatuses =
            new List<StalkerTargetStatus>();
        private readonly List<StalkerTargetCandidate> _visibleCandidates =
            new List<StalkerTargetCandidate>();
        private readonly Dictionary<PlayerId, int> _v02PerceptionTiers = new Dictionary<PlayerId, int>();
        private readonly Dictionary<PlayerId, int> _v02ScoringTiers = new Dictionary<PlayerId, int>();
        private Guid _v02PerceptionMatch;
        private double _v02NextPerceptionRefresh;
        private PlayerId _v02EncounterPlayer;
        private int _v02EncounterTier = -1;
        private readonly List<StalkerFlashlightObservation> _flashlightObservations =
            new List<StalkerFlashlightObservation>();
        private readonly List<PlayerId> _visibleObjectiveCarrierIds =
            new List<PlayerId>();
        private readonly Dictionary<PlayerId, double> _coreCarryStartedAt =
            new Dictionary<PlayerId, double>();
        private readonly HashSet<PlayerId> _currentCoreCarriers =
            new HashSet<PlayerId>();
        private readonly List<PlayerId> _expiredCoreCarriers =
            new List<PlayerId>();
        private readonly List<HearingObservation> _hearingObservations =
            new List<HearingObservation>();
        private readonly List<RuntimeNoiseEvent> _activeNoiseEvents =
            new List<RuntimeNoiseEvent>();
        private readonly List<PlayerRuntimeIdentity> _strategicPlayers =
            new List<PlayerRuntimeIdentity>();
        private readonly Dictionary<ActivityRoomKey, StrategicOccupancyAccumulator>
            _strategicOccupancyByRoom =
                new Dictionary<ActivityRoomKey, StrategicOccupancyAccumulator>();
        private readonly List<ActivityRoomOccupancy> _strategicOccupancy =
            new List<ActivityRoomOccupancy>();
        private readonly List<StrategicNoisePulse> _strategicNoisePulses =
            new List<StrategicNoisePulse>();
        private readonly StalkerPresentationDriver _presentationDriver = new StalkerPresentationDriver();
        private bool _networkSimulationOwned;
        private AiSimulationStep _lastAuthoritativeStep;
        private StalkerNetworkLifeStateConsequenceSink _productionConsequenceSink;
        private StalkerProductionTelemetryProducer _productionTelemetryProducer;
        private StalkerNetworkPresentationState _lastAuthoritativePresentationState;
        private long _lastLocalBiteEpisodeId;
        private bool _hostMigrationFirstSimulationPending;
        private float _nextHearingDiagnosticTime;

        [Networked] public int ReplicatedSemanticState { get; private set; }
        [Networked] public long ReplicatedAttackEpisodeId { get; private set; }
        [Networked] public int ReplicatedAttackPhase { get; private set; }
        [Networked] public float ReplicatedAttackProgressSeconds { get; private set; }
        [Networked] public NetworkBool ReplicatedAttackHitMomentResolved { get; private set; }
        [Networked] public int ReplicatedAttackOutcome { get; private set; }
        [Networked] public long ReplicatedAttackStartedTick { get; private set; }
        [Networked] public long ReplicatedAttackResolvedTick { get; private set; }
        [Networked] public int ReplicatedPresentationActionValue { get; private set; }
        [Networked] public int ReplicatedPresentationActionOrdinal { get; private set; }
        [Networked] public float ReplicatedPresentationActionProgress01 { get; private set; }
        [Networked] public int ReplicatedSpecialPhaseValue { get; private set; }
        [Networked] public uint ReplicatedSpecialSequenceOrdinal { get; private set; }
        [Networked] public float ReplicatedSpecialPhaseElapsed { get; private set; }
        [Networked] public NetworkBool ReplicatedSpecialVisible { get; private set; }
        private ListenerHearingSensor _hearingSensor;
        private HostRuntimeNoiseService _runtimeNoiseService;
        private Guid _boundHearingMatchId;
        private Guid _boundPatrolMatchId;
        private Guid _boundStrategicPatrolMatchId;
        private double _nextStrategicOccupancySampleSeconds;
        private Guid _boundScenarioMatchId;
        private string _boundScenarioConfigFingerprint;
        private NavMeshAgent _navigationAgent;
        private StalkerAttackResult _previousAttackResult;
        private bool _networkPrefabGuard;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private double _moveDiagStartRealTime;
        private double _moveDiagSimulationSeconds;
        private int _moveDiagStartFrame;
        private int _moveDiagTicks;
        private float _moveDiagDistance;
        private Vector3 _moveDiagLastPosition;
#endif
        private long _aedPursuitHitOrdinal;

        private struct StrategicOccupancyAccumulator
        {
            public int ActiveCount;
            public int HiddenCount;
        }

        public int AuthoritativeSimulationCount { get; private set; }
        public bool HasLastAuthoritativeStep => _lastAuthoritativeStep.IsValid;
        public AiSimulationStep LastAuthoritativeStep => _lastAuthoritativeStep;
        public StalkerNetworkPresentationState LastAuthoritativePresentationState => _lastAuthoritativePresentationState;
        public StalkerPresentationDriver PresentationDriver => _presentationDriver;
        public bool HasStateAuthorityForDebug => Object != null && Object.HasStateAuthority;
        public IStalkerTelemetryProducer TelemetryProducer { get; set; }
        public StalkerTelemetryMonsterIdentity TelemetryMonsterIdentity { get; set; }
        public int TelemetryTerminalOccurrenceCount => _telemetryAdapter.TerminalOccurrenceCount;
        public StalkerTelemetryPublishResult LastAttackTelemetryPublishResult { get; private set; }
        public StalkerTelemetryPublishResult LastSearchTelemetryPublishResult { get; private set; }

        private void Awake()
        {
            EchoProtocol.Audio.GameAudioRuntime.RegisterEnvironmentOwner(this);
            if (acousticBlockerMask.value == 0)
            {
                // Debug.LogWarning(
                    // "[StalkerFusion] acousticBlockerMask is empty; " +
                    // "authoritative hearing cannot classify wall/door occlusion.",
                    // this);
            }

            ResolveLocalDependencies();
            _networkPrefabGuard =
                GetComponent<NetworkObject>() != null;
        }

        private void OnEnable()
        {
            ResolveLocalDependencies();
            ApplyOwnedLegacySuppression();
        }

        private void OnDisable()
        {
            SetLegacySimulationSuppressed(_networkSimulationOwned);
        }

        public bool RestoreRemoteFixedBalanceAuthoritative(
            RemoteFixedBalanceSnapshot snapshot)
        {
            if (snapshot == null
                || Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority)
                return false;

            if (controller == null)
                controller = GetComponent<StalkerController>();

            if (controller == null)
                return false;

            controller.ApplyRemoteFixedBalance(snapshot);
            ApplyMatchDifficulty();
            return true;
        }

        public override void Spawned()
        {
            ResetCabinetNetwork();
            _coreCarryStartedAt.Clear();
            _networkSimulationOwned = true;
            ResolveLocalDependencies();
            if (Object != null && Object.HasStateAuthority)
            {
                ApplyMatchDifficulty();

                if (!NetworkBootstrap.IsHostMigrationResumeActive)
                {
                    RemoteFixedBalanceSnapshot snapshot = null;
                    var authority = MatchAuthorityRuntime.Instance;
                    if (authority != null)
                        authority.TryGetRemoteFixedBalance(out snapshot);
                    controller?.ApplyRemoteFixedBalance(snapshot);
                }
            }
            if (!EchoProtocol.Networking.NetworkBootstrap.IsHostMigrationResumeActive)
            {
                specialEncounterRuntime?.ResetForMatch();
            }
            ResolveLifecycle();
            BindProductionConsequenceSink();
            BindProductionTelemetryProducer();
            _telemetryAdapter.ResetForOwnerLifecycle();
            SetLegacySimulationSuppressed(true);
            ConfigureAuthorityOnlyComponents();
            if (Object != null && Object.HasStateAuthority)
            {
                controller?.SetAuthoritativeLocomotion(true);
// #if UNITY_EDITOR || DEVELOPMENT_BUILD
//                 _moveDiagStartRealTime = Time.realtimeSinceStartupAsDouble;
//                 _moveDiagStartFrame = Time.frameCount;
//                 _moveDiagLastPosition = transform.position;
//                 _moveDiagTicks = 0;
//                 _moveDiagSimulationSeconds = 0d;
//                 _moveDiagDistance = 0f;
// #endif
            }

            // Host Migration keeps the replicated Stalker state.
            if (Object != null
                && Object.HasStateAuthority
                && !EchoProtocol.Networking.NetworkBootstrap.IsHostMigrationResumeActive)
            {
                ReplicatedState = controller != null ? controller.CurrentState : StalkerState.PATROL;
                TargetPlayer = PlayerRef.None;
                CatchCooldown = TickTimer.None;
                ReplicatedSpecialVisible = true;
            }

            if (Object != null) ApplyReplicatedPresentation();

            if (Object != null && Object.HasStateAuthority
                && NetworkBootstrap.IsHostMigrationResumeActive)
            {
                _hostMigrationFirstSimulationPending = true;
                Debug.Log(
                    $"[HM_AI_STALKER_RESTORE]|id={Object.Id}|snapshotState={ReplicatedState}|snapshotTarget={TargetPlayer}|attackSequence={AttackSequence}|attackEpisode={ReplicatedAttackEpisodeId}|controllerState={(controller != null ? controller.CurrentState.ToString() : "missing")}");
            }
        }

        public override void Despawned(NetworkRunner runner, bool hasState)
        {
            ResetCabinetNetwork();
            ResetV02Perception();
            if (hasState && runner != null && runner.IsServer
                && Object != null && Object.HasStateAuthority)
                MatchAuthorityRuntime.Instance?.RecordStalkerDespawn(
                    Object.Id.ToString(), runner.Tick.Raw);
            controller?.SetAuthoritativeLocomotion(false);
            _coreCarryStartedAt.Clear();
            specialEncounterRuntime?.ResetForMatch();
            _networkSimulationOwned = false;
            lifecycle = null;
            _productionConsequenceSink = null;
            if (ReferenceEquals(TelemetryProducer, _productionTelemetryProducer))
            {
                TelemetryProducer = null;
            }

            _productionTelemetryProducer = null;
            TelemetryMonsterIdentity = default;
            _lastAuthoritativeStep = AiSimulationStep.Invalid;
            _lastAuthoritativePresentationState = default;
            _telemetryAdapter.ResetForOwnerLifecycle();
            LastAttackTelemetryPublishResult = StalkerTelemetryPublishResult.RetryableFailure;
            LastSearchTelemetryPublishResult = StalkerTelemetryPublishResult.RetryableFailure;
            _previousAttackResult = StalkerAttackResult.None;
            _hearingSensor?.EndMatch();
            _runtimeNoiseService = null;
            _boundHearingMatchId = Guid.Empty;
            _boundPatrolMatchId = Guid.Empty;
            controller?.ResetStrategicPatrolRuntime();
            _boundStrategicPatrolMatchId = Guid.Empty;
            _nextStrategicOccupancySampleSeconds = 0d;
            _strategicPlayers.Clear();
            _strategicOccupancyByRoom.Clear();
            _strategicOccupancy.Clear();
            _strategicNoisePulses.Clear();
            controller?.ClearScenarioMonsterParameters();
            _boundScenarioMatchId =
                Guid.Empty;
            _boundScenarioConfigFingerprint =
                null;
            _hearingObservations.Clear();
            SetLegacySimulationSuppressed(false);
        }

        public override void FixedUpdateNetwork()
        {
            if (EchoProtocol.Cinematics.OpeningCutsceneCoordinator.IsGameplayBlocked) return;
            if (NetworkBootstrap.IsHostMigrationReconciliationPending)
            {
                ClearFrameBuffers();
                return;
            }

            ResolveLocalDependencies();

            if (!CanRunAuthoritativeSimulation())
            {
                ClearFrameBuffers();
                return;
            }

            if (!FusionAiSimulationStepAdapter.TryCreate(Runner, out var step))
            {
                ClearFrameBuffers();
                return;
            }

            var auditFirstSimulation = _hostMigrationFirstSimulationPending;
            var stateBeforeFirstSimulation = ReplicatedState;
            var targetBeforeFirstSimulation = TargetPlayer;
            var attackBeforeFirstSimulation = AttackSequence;

            RefreshAEDv2ProfileAuthoritative();
            BindPatrolVariationFromMatchAuthority();
            BindScenarioConfigFromRegistry();
            _lastAuthoritativeStep = step;
            var pipelineRan = RunAuthoritativePipeline(step);
            controller.TickAuthoritativeLocomotion(step.DeltaSeconds);
// #if UNITY_EDITOR || DEVELOPMENT_BUILD
//             LogAuthoritativeMovementSample(step);
// #endif
            if (!pipelineRan)
            {
                return;
            }

            PublishAuthoritativeState();
            if (auditFirstSimulation)
            {
                _hostMigrationFirstSimulationPending = false;
                Debug.Log(
                    $"[HM_AI_STALKER_FIRST_TICK]|id={Object.Id}|snapshotState={stateBeforeFirstSimulation}|currentState={ReplicatedState}|snapshotTarget={targetBeforeFirstSimulation}|currentTarget={TargetPlayer}|snapshotAttackSeq={attackBeforeFirstSimulation}|currentAttackSeq={AttackSequence}|controllerState={controller.CurrentState}");

                if (stateBeforeFirstSimulation != ReplicatedState
                    || targetBeforeFirstSimulation != TargetPlayer)
                {
                    Debug.LogWarning(
                        $"[HM_AI_STALKER_STATE_CHANGED]|id={Object.Id}|from={stateBeforeFirstSimulation}|to={ReplicatedState}|targetFrom={targetBeforeFirstSimulation}|targetTo={TargetPlayer}|note=inspect whether transition used restored or fresh AI memory");
                }
            }
            if (Runner.IsServer && Object.HasStateAuthority)
            {
                MatchAuthorityRuntime.Instance?.RecordStalkerPursuitSnapshot(
                    Object.Id.ToString(), controller.CurrentState.ToString(),
                    ResolveCurrentControllerTarget(), Runner.Tick.Raw,
                    Runner.TickRate);
            }
            ResolveAuthoritativeAttack();
        }

        public override void Render()
        {
            if (Object != null && Object.IsValid) RenderCabinetWarning();
            if (Object != null && !Object.HasStateAuthority)
            {
                ConsumeReplicatedPresentationState();
                if (ReplicatedAttackOutcome == (int)StalkerAttackOutcome.Hit
                    && ReplicatedAttackEpisodeId > 0L)
                    TryPresentStalkerBite(TargetPlayer, ReplicatedAttackEpisodeId, false);
            }
        }

        private bool CanRunAuthoritativeSimulation()
        {
            if (Runner == null
                || !Runner.IsRunning
                || !Runner.IsServer
                || Object == null
                || !Object.HasStateAuthority
                || controller == null
                || visionSensor == null)
            {
                return false;
            }

            var runnerLifecycle = Runner.GetComponent<FusionPlayerLifecycle>();
            if (lifecycle != runnerLifecycle)
            {
                lifecycle = runnerLifecycle;
                BindProductionConsequenceSink();
                BindProductionTelemetryProducer();
            }

            return lifecycle != null;
        }

        private static int DerivePatrolVariationSeed(Guid matchId)
        {
            var text = matchId.ToString("N");

            unchecked
            {
                uint hash = 2166136261u;

                for (var i = 0; i < text.Length; i++)
                {
                    hash ^= text[i];
                    hash *= 16777619u;
                }

                return (int)hash;
            }
        }

        private void BindPatrolVariationFromMatchAuthority()
        {
            if (controller == null)
            {
                return;
            }

            var authority =
                MatchAuthorityRuntime.Instance;

            if (authority == null
                || !authority.HasStateAuthority
                || !authority.TryGetMatchId(
                    out var matchId)
                || matchId == Guid.Empty)
            {
                return;
            }

            if (_boundPatrolMatchId != matchId)
            {
                specialEncounterRuntime?.ResetForMatch();
                var seed =
                    DerivePatrolVariationSeed(
                        matchId);

                controller.ConfigurePatrolVariation(
                    seed,
                    patrolNearOptimalHopSlack);

                RuntimeLog.Log(
                    RuntimeLogCategory.StalkerPatrol,
                    $"[STK_PATROL][BIND] " +
                    $"match={matchId:D} " +
                    $"seed={seed} " +
                    $"slack={patrolNearOptimalHopSlack}");

                _boundPatrolMatchId =
                    matchId;
            }

            if (controller.SmartPatrolEnabled
                && _boundStrategicPatrolMatchId
                    != matchId
                && controller.BeginStrategicPatrolMatch(
                    matchId))
            {
                _boundStrategicPatrolMatchId =
                    matchId;

                _nextStrategicOccupancySampleSeconds =
                    0d;
            }
        }

        private void BindScenarioConfigFromRegistry()
        {
            if (controller == null)
            {
                return;
            }

            var authority =
                MatchAuthorityRuntime.Instance;

            if (authority == null
                || !authority.HasStateAuthority
                || !authority.TryGetMatchId(
                    out var matchId)
                || matchId == Guid.Empty)
            {
                ClearScenarioConfigBinding();
                return;
            }

            if (!ScenarioConfigRuntimeRegistry
                    .TryGetAppliedConfig(
                        matchId,
                        out var config)
                || config == null)
            {
                ClearScenarioConfigBinding();
                return;
            }

            var fingerprint =
                ScenarioConfigFingerprint.Compute(
                    config);

            if (_boundScenarioMatchId == matchId
                && string.Equals(
                    _boundScenarioConfigFingerprint,
                    fingerprint,
                    StringComparison.Ordinal))
            {
                return;
            }

            controller.ApplyScenarioMonsterParameters(
                config.MonsterParameters, NetworkMatchState.Instance?.IsManagedFixedScenario(matchId) == true);

            _boundScenarioMatchId =
                matchId;

            _boundScenarioConfigFingerprint =
                fingerprint;

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerAed,
                $"[STK_AED][BIND] " +
                $"match={matchId:D} " +
                $"config={config.ScenarioConfigVersion} " +
                $"source={config.ConfigSource} " +
                $"scenarioOverrides={controller.UsesScenarioMonsterOverrides} " +
                $"scenarioChase={config.MonsterParameters.ChaseSpeed:0.###} " +
                $"appliedChase={controller.AppliedChaseSpeed:0.###}");
        }

        private void ClearScenarioConfigBinding()
        {
            if (_boundScenarioMatchId == Guid.Empty
                && string.IsNullOrEmpty(
                    _boundScenarioConfigFingerprint))
            {
                return;
            }

            controller?.ClearScenarioMonsterParameters();

            _boundScenarioMatchId =
                Guid.Empty;

            _boundScenarioConfigFingerprint =
                null;
        }

        private void ResetV02Perception()
        {
            _v02PerceptionMatch = Guid.Empty; _v02PerceptionTiers.Clear(); _v02ScoringTiers.Clear();
            _v02NextPerceptionRefresh = 0; _v02EncounterPlayer = PlayerId.Invalid; _v02EncounterTier = -1;
            _v02LongChaseRecovery.Reset();
            if (!EchoProtocol.Salvage.SalvageSite.IsActive)
                controller?.SetNavigationPathSafetyValidator(AEDV02SceneSource.IsSciFiSafeRoomClearPath);
            controller?.ResetV02PlayerFairness();
        }
        private readonly AEDV02LongChaseRecovery _v02LongChaseRecovery = new AEDV02LongChaseRecovery();
        private void RefreshV02Perception(double seconds)
        {
            var authority = MatchAuthorityRuntime.Instance;
            if (EchoProtocol.Salvage.SalvageSite.IsActive ||
                authority == null || !authority.HasStateAuthority || Object == null || !Object.HasStateAuthority ||
                authority.Difficulty != MatchDifficulty.Normal || authority.RequestedScenarioResolutionMode != ScenarioResolutionMode.Adaptive ||
                ScenarioConfigAuthorityRuntime.Instance?.RuntimeSettings?.PacingV02GameplayEnabled != true ||
                !AEDv2Authority.TryGetV02(authority.MatchId, out _, out _)) { ResetV02Perception(); return; }
            if (_v02PerceptionMatch != authority.MatchId) { ResetV02Perception(); _v02PerceptionMatch = authority.MatchId; }
            controller.SetNavigationPathSafetyValidator(AEDV02SceneSource.IsSciFiSafeRoomClearPath);
            _v02LongChaseRecovery.Observe(controller.CurrentState == StalkerState.CHASE, seconds);
            controller.V02ProactiveSeekPausedUntil = _v02LongChaseRecovery.SeekPausedUntil;
            var locked = controller.CurrentState is StalkerState.DETECT or StalkerState.CHASE or StalkerState.ATTACK or StalkerState.RECOVER
                ? (controller.CurrentTargetId.IsValid ? controller.CurrentTargetId : controller.DetectionTargetId) : PlayerId.Invalid;
            if (locked != _v02EncounterPlayer)
            {
                _v02EncounterPlayer = locked;
                _v02EncounterTier = locked.IsValid && _v02ScoringTiers.TryGetValue(locked, out int captured) ? captured : -1;
            }
            if (IsV02SafeForApply && seconds >= _v02NextPerceptionRefresh)
            {
                _v02NextPerceptionRefresh = seconds + AEDV02PilotPolicy.SensoryRefreshSeconds;
                _v02PerceptionTiers.Clear();
                foreach (var target in _perceptionSnapshots)
                    if (lifecycle.IdentityRegistry.TryGetPlayerRef(target.PlayerId, out var player) &&
                        authority.TryResolveVerifiedBackendUserId(player, out var identity) && Guid.TryParse(identity, out var user))
                        _v02PerceptionTiers[target.PlayerId] = AEDv2Authority.V02StableTier(authority.MatchId, user, DateTime.UtcNow, seconds);
            }
            _v02ScoringTiers.Clear();
            foreach (var target in _perceptionSnapshots) _v02ScoringTiers[target.PlayerId] = ResolveV02PerceptionTier(target.PlayerId);
            controller.V02TargetTiers = _v02ScoringTiers;
        }
        private int ResolveV02PerceptionTier(PlayerId id)
        {
            if (_v02PerceptionMatch == Guid.Empty) return -1;
            if (id == _v02EncounterPlayer && id.IsValid) return _v02EncounterTier;
            var authority = MatchAuthorityRuntime.Instance;
            if (authority == null || authority.MatchId != _v02PerceptionMatch || lifecycle?.IdentityRegistry == null ||
                !lifecycle.IdentityRegistry.TryGetPlayerRef(id, out var player) ||
                !authority.TryResolveVerifiedBackendUserId(player, out var identity) || !Guid.TryParse(identity, out var user) ||
                !AEDv2Authority.TryGetV02Pressure(authority.MatchId, user, DateTime.UtcNow, out _)) return -1;
            return _v02PerceptionTiers.TryGetValue(id, out int tier) ? tier : -1;
        }
        private int ResolveV02NoiseTier(RuntimeNoiseEvent noise)
        {
            if (string.IsNullOrEmpty(noise.SourcePlayerId) || lifecycle?.IdentityRegistry == null) return -1;
            foreach (var target in _perceptionSnapshots)
                if (lifecycle.IdentityRegistry.TryGetPlayerRef(target.PlayerId, out var player) && player.ToString() == noise.SourcePlayerId)
                    return ResolveV02PerceptionTier(target.PlayerId);
            return -1;
        }


        private bool RunAuthoritativePipeline(AiSimulationStep step)
        {
            if (!step.IsValid || controller == null || visionSensor == null)
            {
                ClearFrameBuffers();
                return false;
            }

            if (EchoProtocol.Salvage.SalvageSite.IsActive
                && EchoProtocol.Salvage.SalvageRunState.Instance is { Site: { } site }
                && ResolveReplicatedTarget() is { IsRealPlayer: true } targetPlayer
                && Runner.TryGetPlayerObject(targetPlayer, out var target) && target != null
                && EchoProtocol.Salvage.SalvageRunState.ProtectedFromEnemies(target.gameObject))
            {
                controller.AbandonSalvageTarget(site);
            }

            var frameBuilt = lifecycle != null
                ? _frameBuilder.TryBuild(
                    lifecycle,
                    controller.DetectionTargetId,
                    controller.CurrentTargetId,
                    _perceptionSnapshots,
                    _targetStatuses)
                : TryBuildRunnerPlayerFrame();
            if (!frameBuilt)
            {
                ClearFrameBuffers();
                return false;
            }

            RefreshV02Perception(step.Time.Seconds);
            StalkerPerceptionEvaluator.CollectV02VisibleTargetCandidates(
                visionSensor,
                _perceptionSnapshots,
                step.Time,
                _visibleCandidates,
                ResolveV02PerceptionTier);
            BuildAuthoritativeFlashlightFrame(step.Time);

            StalkerPerceptionTargetSnapshot? sustainedCoreCarrier = null;

            if (_aedv2CorePressureEnabled)
            {
                CollectVisibleObjectiveCarrierIds();
                sustainedCoreCarrier = SelectSustainedCoreCarrier(step.Time.Seconds);
            }
            else
            {
                _visibleObjectiveCarrierIds.Clear();
                _coreCarryStartedAt.Clear();
            }

            var hearingEvaluationTimeUtc =
                DateTime.UtcNow;

            BuildAuthoritativeHearingFrame(
                hearingEvaluationTimeUtc);

            BuildAndApplyStrategicPatrolFrame(
                step,
                hearingEvaluationTimeUtc);

            //
            // Special Encounter must evaluate BEFORE the normal FSM
            // simulation.
            //
            // This is critical for the ATTACK -> RECOVER handoff:
            //
            // Bite causes Player Down
            //      ↓
            // Stalker enters RECOVER
            //      ↓
            // Special runtime sees RECOVER here
            //      ↓
            // Special acquires controller override
            //      ↓
            // controller.Simulate() below cannot advance RECOVER
            // into normal CHASE / SEARCH / PATROL first.
            //
            // Perception frames have already been built above, so Vision,
            // Hearing and target-status information remain fresh.
            //
            if (!AlienHuntMission.Instance) TickCabinetCandidate(step);
            if (AlienHuntMission.Instance) specialEncounterRuntime?.SuppressForPurge();
            else specialEncounterRuntime?.TickAuthoritative(
                Runner,
                lifecycle,
                step);
            PublishCabinetState();

            if (specialEncounterRuntime != null
                && specialEncounterRuntime.IsActive)
            {
                controller.BeginSpecialEncounterOverride();
            }

            if (controller.CurrentState == StalkerState.ATTACK
                || controller.CurrentState == StalkerState.RECOVER
                || (specialEncounterRuntime != null && specialEncounterRuntime.IsActive))
            {
                sustainedCoreCarrier = null;
            }

            if (AlienHuntMission.Instance && NetworkMatchState.Instance)
            {
                var purge = NetworkMatchState.Instance;
                bool hunt = purge.PurgeMood == PurgeBossMood.Hunting;
                if (purge.PurgeRageTier >= 1 && !hunt && purge.PurgeMood == PurgeBossMood.Calm)
                    foreach (var candidate in _visibleCandidates)
                        if ((candidate.Observation.ObservedPosition - transform.position).sqrMagnitude <= 2.5f * 2.5f) { purge.ProvokePurgeBoss(); break; }
                bool frozen = purge.PurgeMood == PurgeBossMood.Warning || purge.PurgeMood == PurgeBossMood.Staggered || purge.IsEnded;
                controller.ApplyPurgePolicy(purge.PurgeRageTier == 0 || hunt, frozen, purge.PurgeChaseSpeed, PurgeBossBalance.PatrolSpeed(purge.HuntBurned));
                UpdatePurgeIntercept(purge, step.Time.Seconds);
                sustainedCoreCarrier=null;
            }
            var input =
                new StalkerSimulationInput(
                    step,
                    _visibleCandidates,
                    _targetStatuses,
                    BuildCurrentAttackTargetSnapshot(controller.CurrentTargetId),
                    _hearingObservations,
                    hearingEvaluationTimeUtc,
                    _visibleObjectiveCarrierIds,
                    sustainedCoreCarrier,
                    _flashlightObservations);

            if (!controller.Simulate(input))
            {
                return false;
            }

            AuthoritativeSimulationCount++;

            PublishReplicatedPresentationState();

            PublishCommittedTelemetryFacts();

            return true;
        }

        public StalkerNetworkPresentationState GetReplicatedPresentationState()
        {
            return new StalkerNetworkPresentationState(
                ToReplicatedSemanticState(ReplicatedSemanticState),
                ReplicatedAttackEpisodeId > 0L
                    ? new StalkerAttackEpisodeId(ReplicatedAttackEpisodeId)
                    : StalkerAttackEpisodeId.Invalid,
                ToReplicatedAttackPhase(ReplicatedAttackPhase),
                ReplicatedAttackProgressSeconds,
                ReplicatedAttackHitMomentResolved,
                ToReplicatedAttackOutcome(ReplicatedAttackOutcome),
                ReplicatedAttackStartedTick,
                ReplicatedAttackResolvedTick,
                ToReplicatedPresentationAction(ReplicatedPresentationActionValue),
                ReplicatedPresentationActionOrdinal,
                ReplicatedPresentationActionProgress01,
                ToReplicatedSpecialPhase(ReplicatedSpecialPhaseValue),
                ReplicatedSpecialSequenceOrdinal,
                ReplicatedSpecialPhaseElapsed,
                ReplicatedSpecialVisible);
        }

        public StalkerPresentationConsumeResult ConsumeReplicatedPresentationState()
        {
            return _presentationDriver.Consume(GetReplicatedPresentationState());
        }

        private void PublishAuthoritativeState()
        {
            ReplicatedState = controller.CurrentState;
            TargetPlayer = ResolveReplicatedTarget();
        }

        private PlayerRef ResolveReplicatedTarget()
        {
            var playerId = controller.CurrentTargetId.IsValid
                ? controller.CurrentTargetId
                : controller.DetectionTargetId;
            if (!playerId.IsValid) return PlayerRef.None;
            if (lifecycle != null && lifecycle.IdentityRegistry.TryGetPlayerRef(playerId, out var lifecyclePlayer))
            {
                return lifecyclePlayer;
            }

            foreach (var player in Runner.ActivePlayers)
            {
                if (CreateRunnerPlayerId(player) == playerId) return player;
            }
            return PlayerRef.None;
        }

        private PlayerRef ResolveCurrentControllerTarget()
        {
            var playerId = controller != null ? controller.CurrentTargetId : PlayerId.Invalid;
            if (!playerId.IsValid || Runner == null) return PlayerRef.None;
            if (lifecycle != null && lifecycle.IdentityRegistry != null
                && lifecycle.IdentityRegistry.TryGetPlayerRef(playerId, out var registered))
                return registered;
            foreach (var player in Runner.ActivePlayers)
                if (CreateRunnerPlayerId(player) == playerId) return player;
            return PlayerRef.None;
        }

        private bool TryBuildRunnerPlayerFrame()
        {
            _perceptionSnapshots.Clear();
            _targetStatuses.Clear();

            foreach (var player in Runner.ActivePlayers)
            {
                if (!Runner.TryGetPlayerObject(player, out var playerObject) || playerObject == null) continue;

                var playerId = CreateRunnerPlayerId(player);
                if (!playerId.IsValid) continue;
                var isGameplayPlayer = !playerObject.TryGetComponent<LobbyPlayerState>(out var lobbyState)
                    || lobbyState.IsGameplayPlayer;
                var isDowned = (playerObject.TryGetComponent<NetworkPlayerLifeState>(out var lifeState) && lifeState.IsDowned)
                    || (playerObject.TryGetComponent<NetworkPlayerHealth>(out var health) && health.IsDowned);
                var isEliminated = lifeState != null && lifeState.IsEliminated;

                var isProtected =
                    lobbyState != null
                    && lobbyState.IsStabilizerBuffed
                    || AEDV02SafeRoomMarker.ContainsExpeditionStartRoom(playerObject.transform.position)
                    || EchoProtocol.Salvage.SalvageRunState.ProtectedFromEnemies(playerObject.gameObject)
                    || (EchoProtocol.Salvage.SalvageSite.IsActive && (isDowned || lifeState != null && !lifeState.CanInitiateAction));

                if (isProtected)
                {
                    var protectedSnapshot =
                        new StalkerTargetEligibilitySnapshot(
                            isGameplayPlayer,
                            true,
                            isDowned,
                            isEliminated,
                            true);

                    _targetStatuses.Add(
                        new StalkerTargetStatus(
                            playerId,
                            StalkerTargetEligibility.Evaluate(
                                protectedSnapshot),
                            false));

                    continue;
                }

                var isHidden =
                    (playerObject.TryGetComponent<
                        PlayerHidingController>(
                        out var hiding)
                     && hiding.IsHidden)
                    || (playerObject.TryGetComponent<
                        NetworkPlayerMovement>(
                        out var netMove)
                        && netMove.IsHidden);

                var eligibilitySnapshot =
                    new StalkerTargetEligibilitySnapshot(
                        isGameplayPlayer,
                        true,
                        isDowned,
                        isEliminated,
                        isHidden
                        || (lifeState != null
                            && lifeState.IsCaught));
                _targetStatuses.Add(new StalkerTargetStatus(
                    playerId,
                    StalkerTargetEligibility.Evaluate(eligibilitySnapshot),
                    isHidden));
                _perceptionSnapshots.Add(new StalkerPerceptionTargetSnapshot(
                    playerId,
                    playerObject.transform,
                    playerObject.transform,
                    eligibilitySnapshot,
                    lobbyState != null
                        && lobbyState.CarriedCoreId.IsValid));
            }

            return true;
        }

        private void BuildAuthoritativeHearingFrame(
            DateTime heardAtUtc)
        {
            _hearingObservations.Clear();
            _activeNoiseEvents.Clear();

            if (_hearingSensor == null)
            {
                return;
            }

            if (heardAtUtc.Kind != DateTimeKind.Utc)
            {
                throw new ArgumentException(
                    "Authoritative hearing frame time must be UTC.",
                    nameof(heardAtUtc));
            }

            var authority =
                MatchAuthorityRuntime.Instance;

            if (authority == null
                || !authority.HasStateAuthority
                || !authority.TryGetMatchId(
                    out var matchId))
            {
                if (_boundHearingMatchId != Guid.Empty)
                {
                    _hearingSensor.EndMatch();
                    _boundHearingMatchId =
                        Guid.Empty;
                }

                _runtimeNoiseService = null;
                return;
            }

            //
            // HostRuntimeNoiseService is shared by the whole match.
            // Stalker only reads its authoritative snapshots.
            //
            _runtimeNoiseService =
                HostRuntimeNoiseService.EnsureExists(
                    authority);

            if (_boundHearingMatchId != matchId)
            {
                _hearingSensor.BeginMatch(
                    matchId);

                //
                // Idempotent for the same match. This also makes
                // late-spawned Stalkers safe if the service binding
                // happened before the monster existed.
                //
                _runtimeNoiseService.BeginMatch(
                    matchId);

                _boundHearingMatchId =
                    matchId;
            }

            var activeEvents =
                _runtimeNoiseService.GetActiveEvents(
                    heardAtUtc);

            for (var i = 0;
                 i < activeEvents.Count;
                 i++)
            {
                _activeNoiseEvents.Add(
                    activeEvents[i]);
            }

            //
            // ListenerHearingSensor owns an ordinal watermark,
            // therefore events must always be evaluated in
            // authoritative publication order.
            //
            _activeNoiseEvents.Sort(
                (left, right) =>
                    left.EventOrderKey.CompareTo(
                        right.EventOrderKey));

            var origin =
                hearingOrigin != null
                    ? hearingOrigin.position
                    : transform.position;

            for (var i = 0;
                 i < _activeNoiseEvents.Count;
                 i++)
            {
                var noiseEvent =
                    _activeNoiseEvents[i];

                if (AEDV02SafeRoomMarker.ContainsExpeditionStartRoom(noiseEvent.WorldPosition))
                    continue;

                if (!_objectiveInvestigationEnabled
                    && IsEasyDisabledObjectiveNoise(noiseEvent))
                {
                    continue;
                }

                if (noiseEvent.NoiseType == RuntimeNoiseType.MACHINE_REPAIR
                    && !controller.IsPositionInsidePatrolZone(
                        noiseEvent.WorldPosition))
                {
                    continue;
                }

                var heard =
                    _hearingSensor.TryEvaluateV02(
                        noiseEvent,
                        origin,
                        heardAtUtc,
                        ResolveV02NoiseTier(noiseEvent),
                        out var observation,
                        out var rejectReason);

                if (heard)
                {
                    _hearingObservations.Add(
                        observation);
                }

                if (RuntimeLog.IsEnabled(
                        RuntimeLogCategory.StalkerHearing)
                    && _hearingSensor.LastEvaluationStatus
                        == ListenerHearingEvaluationStatus.Evaluated)
                {
                    RuntimeLog.Log(
                        RuntimeLogCategory.StalkerHearing,
                        $"[STK_HEARING][EVAL] " +
                        $"type={noiseEvent.NoiseType} " +
                        $"distance={Vector3.Distance(origin, noiseEvent.WorldPosition):F2} " +
                        $"radius={noiseEvent.HearingRadius:F2} " +
                        $"loudness={noiseEvent.Loudness:F3} " +
                        $"result={(heard ? "HEARD" : "REJECT")} " +
                        $"reject={rejectReason} " +
                        $"noisePos={noiseEvent.WorldPosition} " +
                        $"origin={origin}",
                        this);
                }
            }

            LogHearingFrameDiagnostic(
                origin,
                heardAtUtc);
        }

        private void BuildAndApplyStrategicPatrolFrame(
            AiSimulationStep step,
            DateTime nowUtc)
        {
            if (!step.IsValid
                || nowUtc.Kind != DateTimeKind.Utc
                || controller == null
                || !controller.SmartPatrolEnabled
                || lifecycle == null
                || Runner == null
                || !Runner.IsServer
                || Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority
                || _boundStrategicPatrolMatchId == Guid.Empty)
            {
                return;
            }

            // Exact player/noise world positions are consumed only here to resolve
            // logical ActivityRoomKey. They are not retained in the strategic frame.
            var sampleInterval = Math.Max(
                0.1d,
                controller.SmartPatrolOccupancySampleIntervalSeconds);
            var hasOccupancySample =
                step.Time.Seconds >= _nextStrategicOccupancySampleSeconds;

            if (hasOccupancySample)
            {
                _nextStrategicOccupancySampleSeconds =
                    step.Time.Seconds + sampleInterval;
                _strategicPlayers.Clear();
                _strategicOccupancyByRoom.Clear();
                _strategicOccupancy.Clear();
                lifecycle.EntityRegistry.CollectActiveEntities(
                    _strategicPlayers);

                for (var i = 0; i < _strategicPlayers.Count; i++)
                {
                    var identity = _strategicPlayers[i];
                    if (identity == null || !identity.IsBound)
                    {
                        continue;
                    }

                    var lobbyState = identity.GetComponent<LobbyPlayerState>();
                    if (lobbyState != null
                        && lobbyState.Object != null
                        && lobbyState.Object.IsValid
                        && !lobbyState.IsGameplayPlayer)
                    {
                        continue;
                    }

                    var lifeState =
                        identity.GetComponent<NetworkPlayerLifeState>();

                    if (lifeState == null
                        || lifeState.Object == null
                        || !lifeState.Object.IsValid
                        || lifeState.Status != NetworkPlayerLifeStatus.Alive)
                    {
                        continue;
                    }

                    if (!controller.TryResolveStrategicActivityRoom(
                            identity.EntityRoot.position,
                            out var room))
                    {
                        continue;
                    }

                    var movement = identity.GetComponent<NetworkPlayerMovement>();
                    var hidden = movement != null && movement.IsHidden;
                    var hiding = identity.GetComponent<PlayerHidingController>();
                    hidden |= hiding != null && hiding.IsHidden;

                    _strategicOccupancyByRoom.TryGetValue(
                        room,
                        out var accumulator);
                    accumulator.ActiveCount++;
                    if (hidden)
                    {
                        accumulator.HiddenCount++;
                    }

                    _strategicOccupancyByRoom[room] = accumulator;
                }

                foreach (var pair in _strategicOccupancyByRoom)
                {
                    _strategicOccupancy.Add(new ActivityRoomOccupancy(
                        pair.Key,
                        pair.Value.ActiveCount,
                        pair.Value.HiddenCount));
                }

                _strategicOccupancy.Sort(
                    (left, right) => left.Room.CompareTo(right.Room));
            }

            _strategicNoisePulses.Clear();
            for (var i = 0; i < _activeNoiseEvents.Count; i++)
            {
                var noise = _activeNoiseEvents[i];
                if (!_objectiveInvestigationEnabled && IsEasyDisabledObjectiveNoise(noise))
                    continue;
                if (noise.NoiseType == RuntimeNoiseType.VEHICLE_PUSH)
                {
                    continue;
                }

                if (!controller.TryResolveStrategicActivityRoom(
                        noise.WorldPosition,
                        out var room))
                {
                    continue;
                }

                _strategicNoisePulses.Add(new StrategicNoisePulse(
                    noise.NoiseEventId,
                    room,
                    Mathf.Clamp01((float)noise.Loudness),
                    noise.NoiseType == RuntimeNoiseType.CORE_INSERT));
            }

            var legalLastKnownRoom = ActivityRoomKey.Invalid;
            var hasLegalLastKnownRoom =
                controller.HasLastKnownPosition
                && controller.CurrentState == StalkerState.SEARCH
                && controller.TryResolveStrategicActivityRoom(
                    controller.LastKnownPosition,
                    out legalLastKnownRoom);

            var frame = new StalkerStrategicWorldFrame(
                step.Time.Seconds,
                hasOccupancySample,
                _strategicOccupancy,
                _strategicNoisePulses,
                hasLegalLastKnownRoom,
                hasLegalLastKnownRoom
                    ? legalLastKnownRoom
                    : ActivityRoomKey.Invalid);

            controller.ApplyStrategicWorldFrame(frame);
        }

        private void LogHearingFrameDiagnostic(
            Vector3 origin,
            DateTime heardAtUtc)
        {
            if (_activeNoiseEvents.Count <= 0)
            {
                _nextHearingDiagnosticTime = 0f;
                return;
            }

            if (!RuntimeLog.IsEnabled(
                    RuntimeLogCategory.StalkerHearing))
            {
                return;
            }

            var now = Time.unscaledTime;

            if (now < _nextHearingDiagnosticTime)
            {
                return;
            }

            RuntimeLog.Log(
                RuntimeLogCategory.StalkerHearing,
                $"[STK_HEARING][FRAME] " +
                $"activeNoise={_activeNoiseEvents.Count} " +
                $"heard={_hearingObservations.Count} " +
                $"origin={origin} " +
                $"utc={heardAtUtc:O}");

            _nextHearingDiagnosticTime =
                now
                + Mathf.Max(
                    0.1f,
                    hearingDiagnosticIntervalSeconds);
        }

        private PlayerId CreateRunnerPlayerId(PlayerRef player)
        {
            var actorId = Runner.GetPlayerActorId(player) ?? player.PlayerId;
            return actorId >= 0 ? new PlayerId(actorId + 1) : PlayerId.Invalid;
        }

        private void ResolveAuthoritativeAttack()
        {
            // The production sink already commits the hit at the validated attack moment.
            if (controller.AttackConsequenceSink == _productionConsequenceSink && _productionConsequenceSink != null)
                return;
            var attackResult = controller.LastAttackResult;
            if (attackResult == StalkerAttackResult.Hit
                && _previousAttackResult != StalkerAttackResult.Hit)
            {
                TryApplyAuthoritativeAttackDamage();
            }

            _previousAttackResult = attackResult;
        }

        private bool TryApplyAuthoritativeAttackDamage()
        {
            if (AlienHuntMission.Instance != null && NetworkMatchState.Instance != null
                && NetworkMatchState.Instance.PurgeUvContact) return false;
            if (!Object.HasStateAuthority
                || !TargetPlayer.IsRealPlayer
                || !Runner.TryGetPlayerObject(TargetPlayer, out var playerObject)
                || playerObject.InputAuthority != TargetPlayer)
            {
                // UnityEngine.Debug.LogWarning("[StalkerFusion] Rejected attack damage: authoritative target is unavailable.");
                return false;
            }

            var delta = playerObject.transform.position - transform.position;
            if (delta.sqrMagnitude > maximumDamageDistance * maximumDamageDistance)
            {
                // UnityEngine.Debug.LogWarning(
                    // $"[StalkerFusion] Rejected attack damage against {TargetPlayer}: target left range.");
                return false;
            }

            bool applied = false;
            if (playerObject.TryGetComponent<NetworkPlayerLifeState>(out var lifeState))
            {
                return TryCatchPlayer(lifeState);
            }

            if (playerObject.TryGetComponent<NetworkPlayerHealth>(out var health))
            {
                applied |= health.TryApplyAuthoritativeDamage(Object, attackDamage);
            }

            if (!applied)
            {
                // UnityEngine.Debug.LogWarning(
                    // $"[StalkerFusion] Rejected attack damage against {TargetPlayer}: health/life state unavailable.");
                return false;
            }

            AttackSequence++;
            RuntimeLog.Log(
                RuntimeLogCategory.StalkerCombat,
                $"[StalkerFusion] Attack committed target={TargetPlayer}, sequence={AttackSequence}, " +
                $"damage={attackDamage}.");
            return true;
        }

        private void RefreshAEDv2ProfileAuthoritative()
        {
            var authority = MatchAuthorityRuntime.Instance;
            if (authority == null || !authority.TryGetMatchId(out var matchId))
                return;
            if (authority.Difficulty == MatchDifficulty.Normal && AEDv2Authority.TryGetV02(matchId, out _, out var v02Revision))
            {
                if ((V02AppliedRevision != v02Revision || V02ConsumerMatchId.ToString() != matchId.ToString("D")) && IsV02SafeForApply)
                    ApplyMatchDifficulty();
                return;
            }
            uint revision = 0;
            bool active = authority.Difficulty == MatchDifficulty.Normal &&
                AEDv2Authority.TryGetApplied(matchId, out _, out revision);
            if ((active && (!_aedv2Applied || revision != _aedv2AppliedRevision)) ||
                (!active && (_aedv2Applied || V02AppliedRevision > 0)))
            {
                if (controller == null ||
                    controller.CurrentState == StalkerState.ATTACK ||
                    controller.CurrentState == StalkerState.RECOVER ||
                    controller.SpecialEncounterOverrideActive)
                    return;
                ApplyMatchDifficulty();
            }
        }

        private void ApplyMatchDifficulty()
        {
            if(EchoProtocol.Salvage.SalvageSite.IsActive) return;
            var authority = MatchAuthorityRuntime.Instance;
            var difficulty = authority != null ? authority.Difficulty : MatchDifficulty.Normal;
            var profile = MatchDifficultyProfiles.Get(difficulty);
            AEDv2Plan tuning = null;
            uint revision = 0;
            bool useAEDv2 = difficulty == MatchDifficulty.Normal &&
                authority != null && authority.TryGetMatchId(out var matchId) &&
                AEDv2Authority.TryGetApplied(matchId, out tuning, out revision);
            AEDV02Plan v02 = null;
            int v02Revision = 0;
            bool useV02 = difficulty == MatchDifficulty.Normal && authority != null && authority.TryGetMatchId(out var v02Match)
                && AEDv2Authority.TryGetV02(v02Match, out v02, out v02Revision);
            if (useV02) useAEDv2 = false;
            if (useAEDv2) profile = AEDv2GameplayBridge.ToNormalDifficultyProfile(tuning);
            bool automatic = useV02 && authority.HasAutomaticBalance;
            if (useV02 && !automatic) profile = AEDv2GameplayBridge.ToV02NormalDifficultyProfile(v02);

            float? AutomaticValue(AEDV02Key key) => automatic ? (float)authority.V02StalkerValue(v02, key) : (float?)null;
            controller?.SetAutomaticAdaptiveTuning(AutomaticValue(AEDV02Key.ChaseSpeed),
                AutomaticValue(AEDV02Key.DetectionAcquireSeconds), AutomaticValue(AEDV02Key.SearchSeconds));
            controller?.SetAEDv2ProfileOwnership(useAEDv2 || useV02);
            controller?.ApplyMatchDifficulty(profile);
            coreCarrierPursuitDelaySeconds = profile.CoreCarrierPursuitDelaySeconds;
            hearingRangeMultiplier = AutomaticValue(AEDV02Key.HearingMultiplier) ?? RemoteFixedBalanceSnapshot.GameplayValue("stalkerHearing", profile.HearingRangeMultiplier);
            _objectiveInvestigationEnabled = profile.ObjectiveInvestigationEnabled;
            _aedv2CorePressureEnabled = useAEDv2
                ? tuning.Get(AEDv2Key.CoreCarrierPressureEnabled) != 0
                : profile.ObjectiveInvestigationEnabled;
            // Flashlight exposure is a fixed player-learnable rule, not an AED knob.
            _flashlightReactionEnabled = difficulty != MatchDifficulty.Easy;
            specialEncounterRuntime?.SetCooldownSeconds(AutomaticValue(AEDV02Key.SpecialCooldownSeconds) ?? RemoteFixedBalanceSnapshot.GameplayValue(
                "stalkerSpecialCooldown", profile.SpecialEncounterCooldownSeconds));

            controller?.ApplyAEDv2Pacing(
                useV02 ? (float)authority.V02StalkerValue(v02, AEDV02Key.PostChaseCooldownSeconds) : useAEDv2 ? (float)tuning.Get(AEDv2Key.PostChaseCooldownSeconds) : 18f,
                useAEDv2 ? (float)tuning.Get(AEDv2Key.PostAttackCooldownSeconds) : 22f,
                useAEDv2 ? (float)tuning.Get(AEDv2Key.SameRoomCooldownSeconds) : 15f);
            specialEncounterRuntime?.SetAEDv2Pacing(
                useAEDv2 ? (float)tuning.Get(AEDv2Key.JumpEntryReuseSeconds) : 120f,
                useAEDv2 ? (float)tuning.Get(AEDv2Key.PostSpecialCooldownSeconds) : 20f);
            _aedv2Applied = useAEDv2;
            _aedv2AppliedRevision = useAEDv2 ? revision : 0;
            V02AppliedRevision = useV02 ? v02Revision : 0;
            if (Object != null && Object.IsValid && Object.HasStateAuthority)
            {
                V02ConsumerRevision = 0; V02ConsumerFingerprint = default; V02ConsumerMatchId = default;
                if (useV02)
                {
                    bool observed = true;
                    for (int index = 0; index < 6; index++)
                    {
                        if (!TryReadV02ConsumerValue((AEDV02Key)index, out var actual) || Math.Abs(actual - authority.V02StalkerValue(v02, (AEDV02Key)index)) >= .0001)
                        { observed = false; break; }
                        V02ConsumerValues.Set(index, actual);
                    }
                    if (observed) { V02ConsumerMatchId = authority.MatchId.ToString("D"); V02ConsumerFingerprint = v02.Fingerprint(); V02ConsumerRevision = v02Revision; }
                }
            }
            if (useAEDv2)
                AEDv2E2ELog.State("STALKER_TUNING_APPLIED");
            _hearingSensor = null;
            ResolveLocalDependencies();
        }

        private static bool IsEasyDisabledObjectiveNoise(
            RuntimeNoiseEvent noiseEvent)
        {
            switch (noiseEvent.NoiseType)
            {
                case RuntimeNoiseType.MACHINE_REPAIR:
                case RuntimeNoiseType.MACHINE_OVERLOAD:
                case RuntimeNoiseType.TERMINAL_DOWNLOAD:
                case RuntimeNoiseType.VEHICLE_PUSH:
                case RuntimeNoiseType.CHARGE_TRANSFER:
                case RuntimeNoiseType.POWER_SURGE:
                    return true;

                case RuntimeNoiseType.INTERACTION:
                    return IsEasyDisabledObjectiveInteraction(
                        noiseEvent.NoiseEventId);

                default:
                    return false;
            }
        }

        private static bool IsEasyDisabledObjectiveInteraction(
            string noiseEventId)
        {
            if (string.IsNullOrWhiteSpace(
                    noiseEventId))
            {
                return false;
            }

            return noiseEventId.IndexOf(
                       ":noise:relay-interaction:",
                       StringComparison.Ordinal)
                   >= 0
                || noiseEventId.IndexOf(
                       ":noise:security-terminal:",
                       StringComparison.Ordinal)
                   >= 0;
        }

        private void ResolveLocalDependencies()
        {
            if (controller == null)
            {
                controller =
                    GetComponent<StalkerController>();
            }

            if (visionSensor == null)
            {
                visionSensor =
                    GetComponent<StalkerVisionSensor>();
            }

            if (_hearingSensor == null)
            {
                _hearingSensor =
                    new ListenerHearingSensor(
                        new UnityListenerOcclusionResolver(
                            acousticBlockerMask,
                            transform,
                            triggerInteraction:
                                QueryTriggerInteraction.Ignore),
                        new ListenerHearingPolicy(
                            hearingThreshold,
                            closedDoorMultiplier,
                            wallMultiplier,
                            hearingRangeMultiplier));
            }

            if (_navigationAgent == null)
            {
                _navigationAgent =
                    GetComponent<NavMeshAgent>();
            }

            if (specialEncounterRuntime == null)
            {
                specialEncounterRuntime =
                    GetComponent<
                        StalkerSpecialEncounterRuntime>();
            }

            if (specialEncounterRuntime == null)
            {
                specialEncounterRuntime =
                    gameObject.AddComponent<
                        StalkerSpecialEncounterRuntime>();
            }
        }

        private void ResolveLifecycle()
        {
            var runner = Runner;
            if (runner == null)
            {
                lifecycle = null;
                return;
            }

            lifecycle = runner.GetComponent<FusionPlayerLifecycle>();
            BindProductionConsequenceSink();
            BindProductionTelemetryProducer();
        }

        private void BindProductionConsequenceSink()
        {
            if (controller == null
                || lifecycle == null
                || Runner == null
                || !Runner.IsServer
                || Object == null
                || !Object.HasStateAuthority)
            {
                return;
            }

            _productionConsequenceSink ??=
                new StalkerNetworkLifeStateConsequenceSink(
                    Runner,
                    lifecycle.IdentityRegistry,
                    OnPlayerDownedByStalkerAuthoritative,
                    OnStalkerHitAppliedAuthoritative,
                    transform);
            if (controller.AttackConsequenceSink == null
                || controller.AttackConsequenceSink is StalkerDiagnosticAttackConsequenceSink)
            {
                controller.AttackConsequenceSink = _productionConsequenceSink;
            }
        }

        private void OnStalkerHitAppliedAuthoritative(
            PlayerId playerId)
        {
            if (Object == null
                || !Object.HasStateAuthority
                || !playerId.IsValid
                || lifecycle == null
                || lifecycle.IdentityRegistry == null
                || !lifecycle.IdentityRegistry.TryGetPlayerRef(
                    playerId,
                    out var targetPlayer)
                || !targetPlayer.IsRealPlayer)
            {
                return;
            }

            var authority = MatchAuthorityRuntime.Instance;
            var occurrence = $"stalker-hit:{Object.Id}:{++_aedPursuitHitOrdinal}";
            var tick = Runner != null ? Runner.Tick.Raw : 0L;
            authority?.RecordStalkerPursuitFact(Object.Id.ToString(), targetPlayer,
                AEDPursuitFactKindV1.Hit, occurrence, tick,
                "STALKER_HIT_COMMITTED");
            if (Runner != null
                && Runner.TryGetPlayerObject(targetPlayer, out var playerObject)
                && playerObject != null
                && playerObject.TryGetComponent<NetworkPlayerLifeState>(out var life)
                && life.IsEliminated)
                authority?.RecordStalkerPursuitFact(Object.Id.ToString(), targetPlayer,
                    AEDPursuitFactKindV1.Eliminated, occurrence + ":eliminated",
                    tick, "STALKER_DIRECT_HIT", true);

            if (EchoProtocol.Salvage.SalvageSite.IsActive) return;
            var episodeId = controller.ActiveAttackEpisodeId.Value;
            Debug.Log($"[Stalker] Hit committed for {targetPlayer}, bite episode {episodeId}.");
            TryPresentStalkerBite(targetPlayer, episodeId, false);
            RPC_PlayStalkerBite(targetPlayer, episodeId);
        }

        [Rpc(
            RpcSources.StateAuthority,
            RpcTargets.All)]
        private void RPC_PlayStalkerBite(
            [RpcTarget] PlayerRef targetPlayer,
            long episodeId)
        {
            TryPresentStalkerBite(targetPlayer, episodeId, true);
        }

        private void TryPresentStalkerBite(PlayerRef targetPlayer, long episodeId, bool warnIfMissing)
        {
            if (EchoProtocol.Salvage.SalvageSite.IsActive || Runner == null
                || !Runner.IsRunning
                || !targetPlayer.IsRealPlayer
                || Runner.LocalPlayer != targetPlayer
                || episodeId <= 0L
                || _lastLocalBiteEpisodeId == episodeId)
            {
                return;
            }

            Runner.TryGetPlayerObject(targetPlayer, out var playerObject);
            if (playerObject == null)
            {
                // The targeted RPC can arrive before the client player-object mapping.
                foreach (var life in FindObjectsByType<NetworkPlayerLifeState>(FindObjectsInactive.Exclude))
                {
                    if (life.Object != null && life.Object.IsValid
                        && life.Object.Runner == Runner
                        && life.Object.InputAuthority == targetPlayer)
                    {
                        playerObject = life.Object;
                        break;
                    }
                }
            }

            if (playerObject == null)
            {
                if (warnIfMissing)
                    Debug.LogWarning($"[Stalker] Bite jumpscare skipped: player object missing for {targetPlayer}.");
                return;
            }

            var jumpscare =
                playerObject.GetComponent<
                    PlayerJumpscareController>();

            var stalkerPresenter =
                GetComponent<
                    StalkerAnimatorPresenter>();

            if (jumpscare == null
                || stalkerPresenter == null)
            {
                if (warnIfMissing)
                    Debug.LogWarning($"[Stalker] Bite jumpscare skipped: presentation component missing for {targetPlayer}.");
                return;
            }

            _lastLocalBiteEpisodeId = episodeId;
            jumpscare.PlayStalkerBite(
                stalkerPresenter);
            Debug.Log($"[Stalker] Local bite jumpscare requested for {targetPlayer}, episode {episodeId}.");
        }

        private void OnPlayerDownedByStalkerAuthoritative(
            StalkerDownedPlayerFact fact)
        {
            if (AlienHuntMission.Instance || EchoProtocol.Salvage.SalvageSite.IsActive) return;
            if (Object == null
                || !Object.HasStateAuthority
                || !fact.IsValid)
            {
                return;
            }

            if (lifecycle != null && lifecycle.IdentityRegistry != null
                && lifecycle.IdentityRegistry.TryGetPlayerRef(fact.PlayerId, out var downedPlayer))
                MatchAuthorityRuntime.Instance?.RecordStalkerPursuitFact(
                    Object.Id.ToString(), downedPlayer, AEDPursuitFactKindV1.Downed,
                    $"stalker-down:{Object.Id}:{fact.AttackEpisodeId.Value}",
                    Runner != null ? Runner.Tick.Raw : 0L,
                    "STALKER_ATTACK");

            if (specialEncounterRuntime == null)
            {
                ResolveLocalDependencies();
            }

            if (specialEncounterRuntime == null)
            {
                RuntimeLog.Log(
                    RuntimeLogCategory.StalkerCombat,
                    "[STK_SPECIAL][ARM_FAILED] " +
                    "runtime-missing");

                return;
            }

            specialEncounterRuntime.Arm(fact);
        }

        private void BindProductionTelemetryProducer()
        {
            if (Runner == null
                || !Runner.IsServer
                || Object == null
                || !Object.HasStateAuthority)
            {
                return;
            }

            var monsterIdentity = ResolveTelemetryMonsterIdentity();
            if (!monsterIdentity.IsValid)
            {
                return;
            }

            TelemetryMonsterIdentity = monsterIdentity;
            if (TelemetryProducer != null && !ReferenceEquals(TelemetryProducer, _productionTelemetryProducer))
            {
                return;
            }

            _productionTelemetryProducer ??= new StalkerProductionTelemetryProducer();
            TelemetryProducer = _productionTelemetryProducer;
        }

        private StalkerTelemetryMonsterIdentity ResolveTelemetryMonsterIdentity()
        {
            return Object == null
                ? default
                : new StalkerTelemetryMonsterIdentity(Object.Id.ToString());
        }

        private void SetLegacySimulationSuppressed(bool suppressed)
        {
            if (controller != null)
            {
                controller.SuppressLegacyUpdateSimulation = suppressed;
            }
        }

        private void ApplyOwnedLegacySuppression()
        {
            if (_networkSimulationOwned)
            {
                SetLegacySimulationSuppressed(true);
            }
        }

        private void BuildAuthoritativeFlashlightFrame(
            AiSimulationTime observedAt)
        {
            _flashlightObservations.Clear();

            if (!_flashlightReactionEnabled)
            {
                return;
            }

            foreach (StalkerPerceptionTargetSnapshot snapshot
                     in _perceptionSnapshots)
            {
                Transform playerRoot = snapshot.TargetHierarchyRoot;
                if (playerRoot == null)
                {
                    continue;
                }

                NetworkPlayerFlashlight flashlight = playerRoot.GetComponent<NetworkPlayerFlashlight>();
                if (flashlight == null || !flashlight.IsEmittingLight)
                {
                    continue;
                }

                NetworkPlayerMovement movement = playerRoot.GetComponent<NetworkPlayerMovement>();
                bool hidden = movement != null && movement.IsHidden;
                ulong hideSpotId = hidden && movement != null
                    ? movement.CurrentHideSpotId
                    : 0UL;
                if (hidden && hideSpotId == 0UL)
                {
                    continue;
                }

                if (!hidden
                    && visionSensor.IsIlluminatedByFlashlight(
                        flashlight.BeamTransform,
                        playerRoot,
                        flashlight.BeamRange,
                        flashlight.BeamSpotAngle))
                {
                    TryAddFlashlightExposedCandidate(snapshot, observedAt);
                    continue;
                }

                if (visionSensor.TryGetVisibleFlashlightClue(
                        flashlight.BeamTransform, playerRoot, flashlight.BeamRange,
                        flashlight.BeamSpotAngle, out Vector3 cluePosition))
                {
                    _flashlightObservations.Add(new StalkerFlashlightObservation(
                        cluePosition, flashlight.BeamTransform.forward, hidden, hideSpotId));
                }
            }
        }

        private void TryAddFlashlightExposedCandidate(
            StalkerPerceptionTargetSnapshot snapshot,
            AiSimulationTime observedAt)
        {
            if (!snapshot.PlayerId.IsValid || snapshot.TargetSample == null)
            {
                return;
            }

            for (var i = 0; i < _visibleCandidates.Count; i++)
            {
                if (_visibleCandidates[i].Observation.PlayerId == snapshot.PlayerId)
                {
                    return;
                }
            }

            var eligibility = StalkerTargetEligibility.Evaluate(snapshot.EligibilitySnapshot);
            if (!eligibility.Eligible)
            {
                return;
            }

            Vector3 observedPosition = snapshot.TargetSample.position;
            Vector3 toPlayer = observedPosition - transform.position;
            float distance = toPlayer.magnitude;
            Vector3 observedDirection = distance > Mathf.Epsilon
                ? toPlayer / distance
                : transform.forward;
            var observation = new VisionObservation(
                snapshot.PlayerId,
                observedPosition,
                observedDirection,
                observedAt,
                distance);

            _visibleCandidates.Add(new StalkerTargetCandidate(observation, eligibility));
        }

        private void ClearFrameBuffers()
        {
            _coreCarryStartedAt.Clear();
            _perceptionSnapshots.Clear();
            _targetStatuses.Clear();
            _visibleCandidates.Clear();
            _flashlightObservations.Clear();
            _visibleObjectiveCarrierIds.Clear();
            _hearingObservations.Clear();
            _activeNoiseEvents.Clear();
        }

        private StalkerPerceptionTargetSnapshot? SelectSustainedCoreCarrier(double nowSeconds)
        {
            _currentCoreCarriers.Clear();
            StalkerPerceptionTargetSnapshot? selected = null;
            var bestDistanceSquared = float.PositiveInfinity;

            for (var i = 0; i < _perceptionSnapshots.Count; i++)
            {
                var snapshot = _perceptionSnapshots[i];
                if (!snapshot.IsObjectiveCarrier
                    || !StalkerTargetEligibility.Evaluate(snapshot.EligibilitySnapshot).Eligible
                    || snapshot.TargetSample == null)
                {
                    continue;
                }

                _currentCoreCarriers.Add(snapshot.PlayerId);
                if (!_coreCarryStartedAt.TryGetValue(snapshot.PlayerId, out var startedAt))
                {
                    _coreCarryStartedAt.Add(snapshot.PlayerId, nowSeconds);
                    continue;
                }

                if (nowSeconds - startedAt < coreCarrierPursuitDelaySeconds
                    || !controller.CanPursueCoreCarrierAt(snapshot.TargetSample.position))
                {
                    continue;
                }

                var distanceSquared = (snapshot.TargetSample.position - transform.position).sqrMagnitude;
                if (distanceSquared < bestDistanceSquared)
                {
                    bestDistanceSquared = distanceSquared;
                    selected = snapshot;
                }
            }

            _expiredCoreCarriers.Clear();
            foreach (var playerId in _coreCarryStartedAt.Keys)
            {
                if (!_currentCoreCarriers.Contains(playerId))
                {
                    _expiredCoreCarriers.Add(playerId);
                }
            }

            for (var i = 0; i < _expiredCoreCarriers.Count; i++)
            {
                _coreCarryStartedAt.Remove(_expiredCoreCarriers[i]);
            }

            return selected;
        }

        private void CollectVisibleObjectiveCarrierIds()
        {
            _visibleObjectiveCarrierIds.Clear();

            for (var i = 0; i < _visibleCandidates.Count; i++)
            {
                var playerId =
                    _visibleCandidates[i].Observation.PlayerId;

                for (var j = 0; j < _perceptionSnapshots.Count; j++)
                {
                    var snapshot = _perceptionSnapshots[j];
                    if (snapshot.PlayerId == playerId
                        && snapshot.IsObjectiveCarrier)
                    {
                        _visibleObjectiveCarrierIds.Add(playerId);
                        break;
                    }
                }
            }
        }

        private void PublishReplicatedPresentationState()
        {
            if (controller == null)
            {
                return;
            }

            _lastAuthoritativePresentationState = BuildCurrentPresentationState();

            if (Object == null || !Object.HasStateAuthority)
            {
                return;
            }

            ReplicatedSemanticState = (int)_lastAuthoritativePresentationState.SemanticState;
            ReplicatedAttackEpisodeId = _lastAuthoritativePresentationState.AttackEpisodeId.IsValid
                ? _lastAuthoritativePresentationState.AttackEpisodeId.Value
                : 0L;
            ReplicatedAttackPhase = (int)_lastAuthoritativePresentationState.AttackPhase;
            ReplicatedAttackProgressSeconds = _lastAuthoritativePresentationState.AttackProgressSeconds;
            ReplicatedAttackHitMomentResolved = _lastAuthoritativePresentationState.AttackHitMomentResolved;
            ReplicatedAttackOutcome = (int)_lastAuthoritativePresentationState.AttackOutcome;
            ReplicatedAttackStartedTick = _lastAuthoritativePresentationState.AttackStartedTick;
            ReplicatedAttackResolvedTick = _lastAuthoritativePresentationState.AttackResolvedTick;
            ReplicatedPresentationActionValue = (int)_lastAuthoritativePresentationState.PresentationAction;
            ReplicatedPresentationActionOrdinal = _lastAuthoritativePresentationState.PresentationActionOrdinal;
            ReplicatedPresentationActionProgress01 = _lastAuthoritativePresentationState.PresentationActionProgress01;
            ReplicatedSpecialPhaseValue = (int)_lastAuthoritativePresentationState.SpecialPhase;
            ReplicatedSpecialSequenceOrdinal = _lastAuthoritativePresentationState.SpecialSequenceOrdinal;
            ReplicatedSpecialPhaseElapsed = _lastAuthoritativePresentationState.SpecialPhaseElapsed;
            ReplicatedSpecialVisible = _lastAuthoritativePresentationState.PresentationVisible;
        }

        private void PublishCommittedTelemetryFacts()
        {
            if (controller == null
                || Runner == null
                || !Runner.IsServer
                || Object == null
                || !Object.HasStateAuthority
                || !TelemetryMonsterIdentity.IsValid
                || TelemetryProducer == null)
            {
                return;
            }

            if (controller.HasCommittedAttackResolutionFact)
            {
                LastAttackTelemetryPublishResult = _telemetryAdapter.TryPublishAttackResolved(
                    TelemetryMonsterIdentity,
                    controller.LastCommittedAttackResolutionFact,
                    TelemetryProducer);
            }

            if (controller.HasCommittedSearchEndedFact)
            {
                LastSearchTelemetryPublishResult = _telemetryAdapter.TryPublishSearchEnded(
                    TelemetryMonsterIdentity,
                    controller.LastCommittedSearchEndedFact,
                    TelemetryProducer);
            }
        }

        private StalkerNetworkPresentationState BuildCurrentPresentationState()
        {
            var activeEpisode = controller.ActiveAttackEpisode;
            var currentAttackActive = activeEpisode.EpisodeId.IsValid
                && (controller.CurrentState == StalkerState.ATTACK || controller.CurrentState == StalkerState.RECOVER);
            var action = ResolvePresentationAction(out var actionProgress);
            var specialPhase = specialEncounterRuntime != null
                ? specialEncounterRuntime.Phase
                : StalkerSpecialEncounterPhase.None;
            var specialSequence = specialEncounterRuntime != null
                ? specialEncounterRuntime.SequenceOrdinal
                : 0u;
            var specialElapsed = specialEncounterRuntime != null
                ? specialEncounterRuntime.PhaseElapsed
                : 0f;
            var visible = specialEncounterRuntime == null || specialEncounterRuntime.PresentationVisible;

            if (!currentAttackActive)
            {
                return new StalkerNetworkPresentationState(
                    controller.CurrentState,
                    StalkerAttackEpisodeId.Invalid,
                    StalkerNetworkAttackPhase.None,
                    0f,
                    false,
                    StalkerAttackOutcome.None,
                    -1L,
                    -1L,
                    action,
                    ResolvePresentationActionOrdinal(action, specialSequence),
                    actionProgress,
                    specialPhase,
                    specialSequence,
                    specialElapsed,
                    visible);
            }

            return new StalkerNetworkPresentationState(
                controller.CurrentState,
                activeEpisode.EpisodeId,
                ResolveAttackPhase(controller.CurrentState, activeEpisode),
                ResolveAttackProgressSeconds(controller.CurrentState, activeEpisode),
                activeEpisode.HitMomentResolved,
                activeEpisode.Outcome,
                activeEpisode.StartedAt.IsValid ? activeEpisode.StartedAt.Tick : -1L,
                activeEpisode.ResolutionTime.IsValid ? activeEpisode.ResolutionTime.Tick : -1L,
                action,
                ResolvePresentationActionOrdinal(action, specialSequence),
                actionProgress,
                specialPhase,
                specialSequence,
                specialElapsed,
                visible);
        }

        private StalkerPresentationAction ResolvePresentationAction(out float progress01)
        {
            progress01 = 0f;
            if (specialEncounterRuntime != null && specialEncounterRuntime.IsActive)
            {
                progress01 = specialEncounterRuntime.PhaseProgress01;
                switch (specialEncounterRuntime.Phase)
                {
                    case StalkerSpecialEncounterPhase.Sniff:
                        return StalkerPresentationAction.SpecialSniff;
                    case StalkerSpecialEncounterPhase.JumpOut:
                        return StalkerPresentationAction.SpecialJumpOut;
                    case StalkerSpecialEncounterPhase.JumpIn:
                        return StalkerPresentationAction.SpecialJumpIn;
                    case StalkerSpecialEncounterPhase.ReactionLock:
                        return StalkerPresentationAction.SpecialReactionRoar;
                    default:
                        return StalkerPresentationAction.None;
                }
            }

            if (controller.CurrentWorldInteractionKind == StalkerWorldInteractionKind.BreakingDoor
                || controller.CurrentWorldInteractionKind == StalkerWorldInteractionKind.BreakingJammer)
            {
                progress01 = controller.WorldInteractionProgress01;
                return StalkerPresentationAction.DoorPunch;
            }

            if (controller.IsSearchLkpSniffActive)
            {
                progress01 = controller.SearchLkpSniffProgress01;
                return StalkerPresentationAction.SearchSniff;
            }

            if (controller.IsSearchPointHoldActive)
            {
                progress01 = controller.SearchPointHoldProgress01;
                return StalkerPresentationAction.SearchSniff;
            }

            return StalkerPresentationAction.None;
        }

        private int ResolvePresentationActionOrdinal(
            StalkerPresentationAction action,
            uint specialSequence)
        {
            if (action == StalkerPresentationAction.SearchSniff)
            {
                return controller.SearchLkpSniffOrdinal;
            }

            if (action == StalkerPresentationAction.None)
            {
                return 0;
            }

            return specialSequence > int.MaxValue ? int.MaxValue : (int)specialSequence;
        }

        private static StalkerNetworkAttackPhase ResolveAttackPhase(
            StalkerState state,
            StalkerAttackEpisode episode)
        {
            if (!episode.EpisodeId.IsValid)
            {
                return StalkerNetworkAttackPhase.None;
            }

            if (state == StalkerState.RECOVER)
            {
                return StalkerNetworkAttackPhase.Recover;
            }

            if (state != StalkerState.ATTACK)
            {
                return StalkerNetworkAttackPhase.None;
            }

            if (episode.HitMomentResolved)
            {
                return StalkerNetworkAttackPhase.Resolved;
            }

            return StalkerNetworkAttackPhase.Windup;
        }

        private float ResolveAttackProgressSeconds(
            StalkerState state,
            StalkerAttackEpisode episode)
        {
            if (state == StalkerState.RECOVER)
            {
                return controller.RecoverElapsedTime;
            }

            return episode.WindupElapsedSeconds;
        }

        private static StalkerState ToReplicatedSemanticState(int value)
        {
            return System.Enum.IsDefined(typeof(StalkerState), value)
                ? (StalkerState)value
                : StalkerState.PATROL;
        }

        private static StalkerNetworkAttackPhase ToReplicatedAttackPhase(int value)
        {
            return System.Enum.IsDefined(typeof(StalkerNetworkAttackPhase), value)
                ? (StalkerNetworkAttackPhase)value
                : StalkerNetworkAttackPhase.None;
        }

        private static StalkerAttackOutcome ToReplicatedAttackOutcome(int value)
        {
            return System.Enum.IsDefined(typeof(StalkerAttackOutcome), value)
                ? (StalkerAttackOutcome)value
                : StalkerAttackOutcome.None;
        }

        private static StalkerPresentationAction ToReplicatedPresentationAction(int value)
        {
            return System.Enum.IsDefined(typeof(StalkerPresentationAction), value)
                ? (StalkerPresentationAction)value
                : StalkerPresentationAction.None;
        }

        private static StalkerSpecialEncounterPhase ToReplicatedSpecialPhase(int value)
        {
            return System.Enum.IsDefined(typeof(StalkerSpecialEncounterPhase), value)
                ? (StalkerSpecialEncounterPhase)value
                : StalkerSpecialEncounterPhase.None;
        }

        private StalkerAttackTargetSnapshot? BuildCurrentAttackTargetSnapshot(PlayerId currentTargetId)
        {
            if (!currentTargetId.IsValid)
            {
                return null;
            }

            for (var i = 0; i < _targetStatuses.Count; i++)
            {
                var status = _targetStatuses[i];
                if (status.PlayerId != currentTargetId)
                {
                    continue;
                }

                if (!status.Eligibility.Eligible)
                {
                    return StalkerAttackTargetSnapshot.Missing(currentTargetId);
                }

                for (var j = 0; j < _perceptionSnapshots.Count; j++)
                {
                    var snapshot = _perceptionSnapshots[j];
                    if (snapshot.PlayerId == currentTargetId && snapshot.TargetHierarchyRoot != null)
                    {
                        bool canRepeatSalvageMelee = controller.CurrentState is StalkerState.CHASE or StalkerState.RECOVER
                            && EchoProtocol.Salvage.SalvageSite.IsActive
                            && EchoProtocol.Salvage.SalvageRunState.Instance is { } run && run.Object != null && run.Object.IsValid
                            && snapshot.TargetHierarchyRoot.GetComponentInParent<NetworkPlayerLifeState>() is { } life
                            && run.CanMainEnemyHit(life, transform.position);
                        return new StalkerAttackTargetSnapshot(
                            currentTargetId,
                            true,
                            snapshot.TargetHierarchyRoot.position,
                            controller.AttackConsequenceSink != null,
                            canRepeatSalvageMelee);
                    }
                }

                return StalkerAttackTargetSnapshot.Missing(currentTargetId);
            }

            return StalkerAttackTargetSnapshot.Missing(currentTargetId);
        }

// #if UNITY_EDITOR || DEVELOPMENT_BUILD
//         private void LogAuthoritativeMovementSample(AiSimulationStep step)
//         {
//             if (Object == null || !Object.HasStateAuthority)
//             {
//                 return;
//             }

//             var position = transform.position;
//             var tickDisplacement = position - _moveDiagLastPosition;
//             var moved = tickDisplacement.magnitude;
//             _moveDiagLastPosition = position;
//             _moveDiagDistance += moved;
//             _moveDiagSimulationSeconds += step.DeltaSeconds;
//             _moveDiagTicks++;

//             var now = Time.realtimeSinceStartupAsDouble;
//             var realSeconds = now - _moveDiagStartRealTime;
//             if (realSeconds < 1d)
//             {
//                 return;
//             }

//             var agent = _navigationAgent;
//             var agentReady = agent != null && agent.enabled && agent.isOnNavMesh;
//             var actualVelocity = step.DeltaSeconds > 0f
//                 ? tickDisplacement / step.DeltaSeconds
//                 : Vector3.zero;
//             Debug.Log(
//                 $"[STK_MOVE_DIAG] id={Object.Id} tick={step.Time.Tick} fps={(Time.frameCount - _moveDiagStartFrame) / realSeconds:F1} " +
//                 $"ticks1s={_moveDiagTicks} sim1s={_moveDiagSimulationSeconds:F3} dt={step.DeltaSeconds:F4} " +
//                 $"state={controller.CurrentState} configuredSpeed={(agentReady ? agent.speed : 0f):F2} " +
//                 $"actualVelocity={actualVelocity} actualSpeed={actualVelocity.magnitude:F2} distance1s={_moveDiagDistance:F2} " +
//                 $"agentVelocity={(agentReady ? agent.velocity.magnitude : 0f):F2} " +
//                 $"desiredVelocity={(agentReady ? agent.desiredVelocity.magnitude : 0f):F2} " +
//                 $"authority={Object.HasStateAuthority}", this);

//             _moveDiagStartRealTime = now;
//             _moveDiagStartFrame = Time.frameCount;
//             _moveDiagTicks = 0;
//             _moveDiagSimulationSeconds = 0d;
//             _moveDiagDistance = 0f;
//         }
// #endif

        private void ConfigureAuthorityOnlyComponents()
        {
            var isAuthority = Object != null && Object.HasStateAuthority;
            SetDecisionComponentsEnabled(isAuthority);
            RuntimeLog.Log(
                RuntimeLogCategory.StalkerLifecycle,
                $"[StalkerFusion] Spawned authority={isAuthority}; " +
                $"NavMesh/vision decision systems enabled={isAuthority}.");
        }

        private void SetDecisionComponentsEnabled(bool enabled)
        {
            if (_navigationAgent != null) _navigationAgent.enabled = enabled;
            if (visionSensor != null) visionSensor.enabled = enabled;
        }

        private void ApplyReplicatedPresentation()
        {
            //
            // Replicated presentation data is consumed by
            // StalkerAnimatorPresenter.
            //
            // Animator writes intentionally live in the presenter so there is
            // exactly one presentation owner.
            //
        }
    }
}
