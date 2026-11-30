using System;
using System.Collections.Generic;
using System.Linq;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.AI.AED;
using EchoProtocol.AI.Listener.Noise;
using EchoProtocol.MatchFlow;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Authority;
using Fusion;
using UnityEngine;
using UnityEngine.InputSystem;

namespace EchoProtocol.Tools.Scanner
{
    [DisallowMultipleComponent]
    public class NetworkFieldScanner : NetworkBehaviour
    {
        public static event Action<NetworkFieldScanner, FieldScannerMode> AnyModeChanged;
        public static event Action<NetworkFieldScanner> AnyScanPulseTriggered;

        public event Action<CoreScanResult> LocalCoreResultReceived;
        public event Action<MotionScanResult> LocalMotionResultReceived;
        public event Action<FieldScannerMode> LocalModeChanged;
        public event Action LocalScanCleared;

        [SerializeField] private FieldScannerTuning _tuning = new FieldScannerTuning();
        public AEDV02ScanSource V02LastScan { get; private set; }

        [Networked, OnChangedRender(nameof(HandleModeChanged))]
        private FieldScannerMode NetworkMode { get; set; }

        [Networked]
        public TickTimer ScanCooldownTimer { get; private set; }

        [Networked, OnChangedRender(nameof(HandlePulseTriggered))]
        private uint NetworkScanPulseOrdinal { get; set; }

        private FieldScannerMode _localMode = FieldScannerMode.Core;
        private uint _localScanPulseOrdinal;

        public FieldScannerMode CurrentMode
        {
            get
            {
                if (Object != null && Object.IsValid)
                {
                    return Object.HasInputAuthority ? _localMode : NetworkMode;
                }
                return _localMode;
            }
            private set
            {
                _localMode = value;
                if (Object != null && Object.IsValid && Object.HasStateAuthority)
                {
                    NetworkMode = value;
                }
            }
        }

        public uint ScanPulseOrdinal
        {
            get
            {
                if (Object != null && Object.IsValid)
                {
                    return NetworkScanPulseOrdinal;
                }
                return _localScanPulseOrdinal;
            }
            private set
            {
                _localScanPulseOrdinal = value;
                if (Object != null && Object.IsValid && Object.HasStateAuthority)
                {
                    NetworkScanPulseOrdinal = value;
                }
            }
        }

        private InputAction _switchModeAction;
        private bool _hadLocalControl;
        private uint _nextSequence;
        private uint _lastProcessedSequence;
        private float _localResultTimer;
        private float _localCooldownTimer;
        private float _localActiveScanTimer;
        private float _realtimeScanTimer;
        private bool _hasLocalActiveResult;
        private CoreScanResult _lastLocalCoreResult = CoreScanResult.Empty;
        private MotionScanResult _lastLocalMotionResult = MotionScanResult.Empty;

        private readonly List<Vector3> _radarOffsets = new List<Vector3>();
        public System.Collections.Generic.IReadOnlyList<Vector3> RadarOffsets => _radarOffsets;
        private readonly List<(Vector3 Position, int Definition)> _salvageCargoHits = new();
        internal IReadOnlyList<(Vector3 Position, int Definition)> SalvageCargoHits => _salvageCargoHits;

        private void RecordSalvageCargoHit(ICoreScanCandidate candidate, bool _)
        {
            if (candidate is EchoProtocol.Salvage.SalvageScrap scrap && scrap.TryPresentationCargo(out var cargo))
                _salvageCargoHits.Add((scrap.WorldPosition, cargo.Definition));
        }
        public float LastRadarSampleTime { get; private set; }

        private FieldScannerTuning _remoteTuning;
        private FieldScannerTuning _salvageTuning;
        public FieldScannerTuning Tuning
        {
            get
            {
                if (EchoProtocol.Salvage.SalvageSite.IsActive)
                    return _salvageTuning ??= _tuning.WithRemoteValues(_tuning.ActiveDuration, _tuning.ScanCooldown, _tuning.CoreRange, _tuning.MotionRange);
                var active = NetworkMatchState.RemoteGameplayValue(NetworkMatchState.RemoteGameplayPresentation.ScannerDuration, _tuning.ActiveDuration);
                var cooldown = NetworkMatchState.RemoteGameplayValue(NetworkMatchState.RemoteGameplayPresentation.ScannerCooldown, _tuning.ScanCooldown);
                var coreRange = NetworkMatchState.RemoteGameplayValue(NetworkMatchState.RemoteGameplayPresentation.ScannerRange, _tuning.CoreRange);
                var motionRange = NetworkMatchState.RemoteGameplayValue(NetworkMatchState.RemoteGameplayPresentation.ScannerRange, _tuning.MotionRange);
                if (active == _tuning.ActiveDuration && cooldown == _tuning.ScanCooldown &&
                    coreRange == _tuning.CoreRange && motionRange == _tuning.MotionRange) return _tuning;
                if (_remoteTuning == null || _remoteTuning.ActiveDuration != active || _remoteTuning.ScanCooldown != cooldown ||
                    _remoteTuning.CoreRange != coreRange || _remoteTuning.MotionRange != motionRange)
                    _remoteTuning = _tuning.WithRemoteValues(active, cooldown, coreRange, motionRange);
                return _remoteTuning;
            }
        }
        public bool HasActiveResult => _hasLocalActiveResult && _localResultTimer > 0f;
        public float ResultRemainingTime => Mathf.Max(0f, _localResultTimer);
        public CoreScanResult CurrentCoreResult => HasActiveResult ? _lastLocalCoreResult : CoreScanResult.Empty;
        public MotionScanResult CurrentMotionResult => HasActiveResult ? _lastLocalMotionResult : MotionScanResult.Empty;

        private bool IsDebugGodModeActive =>
            GetComponent<NetworkPlayerLifeState>()
                ?.DebugGodModeBypassesToolRules == true;

        public string CoreTargetLabel
        {
            get
            {
                if (EchoProtocol.Salvage.SalvageSite.IsActive) return EchoProtocol.Settings.GameLanguage.Choose("VẬT PHẨM", "CARGO");
                if (IsAlienHuntMode)
                {
                    return CurrentMode == FieldScannerMode.Core
                        ? "JERRYCAN"
                        : "MEAT";
                }

                var match = NetworkMatchState.Instance;

                if (match != null
                    && match.Object != null
                    && match.Object.IsValid)
                {
                    if (match.CurrentPhase == NetworkMatchPhase.Zone2Objective)
                    {
                        var zone2 = Zone2MissionDirector.Instance;
                        return zone2 != null
                               && zone2.CurrentStage == Zone2MissionStage.RepairRelays
                            ? "RELAY"
                            : "SECURITY";
                    }

                    if (match.CurrentPhase == NetworkMatchPhase.Zone3FindFrigate)
                    {
                        return "TÀU";
                    }

                    if (match.CurrentPhase == NetworkMatchPhase.Zone3PushFrigate)
                    {
                        return "NHIÊN LIỆU";
                    }
                }

                var flow = FindAnyObjectByType<MatchFlowController>();

                if (flow != null)
                {
                    if (flow.Phase == MatchPhase.SecurityHold
                        || flow.Phase == MatchPhase.PowerPuzzle)
                    {
                        var zone2 = Zone2MissionDirector.Instance;
                        return zone2 != null
                               && zone2.CurrentStage == Zone2MissionStage.RepairRelays
                            ? "RELAY"
                            : "SECURITY";
                    }

                    if (flow.Phase == MatchPhase.Zone3FindFrigate)
                    {
                        return "TÀU";
                    }

                    if (flow.Phase == MatchPhase.Zone3PushFrigate)
                    {
                        return "NHIÊN LIỆU";
                    }
                }

                return "LÕI NĂNG LƯỢNG";
            }
        }

        public float ActiveRemainingTime
        {
            get
            {
                if (Runner != null && Runner.IsRunning && Object != null && Object.IsValid)
                {
                    float rem = ScanCooldownTimer.RemainingTime(Runner) ?? 0f;
                    return Mathf.Max(
                        0f,
                        rem - (IsDebugGodModeActive
                            ? 0f
                            : Tuning.ScanCooldown));
                }
                return Mathf.Max(0f, _localActiveScanTimer);
            }
        }

        public bool IsScanActive => ActiveRemainingTime > 0.02f;

        public bool IsAlienHuntMode =>
            AlienHuntMission.Instance != null;

        public float LocalCooldownRemaining
        {
            get
            {
                if (IsDebugGodModeActive)
                {
                    return 0f;
                }

                if (Runner != null && Runner.IsRunning && Object != null && Object.IsValid)
                {
                    float rem = ScanCooldownTimer.RemainingTime(Runner) ?? 0f;
                    return Mathf.Min(rem, Tuning.ScanCooldown);
                }
                return Mathf.Max(0f, _localCooldownTimer);
            }
        }

        public bool IsCooldownReady
        {
            get
            {
                if (IsDebugGodModeActive)
                {
                    return true;
                }

                if (Runner != null && Runner.IsRunning && Object != null && Object.IsValid)
                {
                    return ScanCooldownTimer.ExpiredOrNotRunning(Runner);
                }
                return _localActiveScanTimer <= 0f && _localCooldownTimer <= 0f;
            }
        }

        private void EnsureTuningDefaults()
        {
            if (_tuning == null)
            {
                _tuning = new FieldScannerTuning();
            }
            if (_tuning.ActiveDuration < 20.0f)
            {
                _tuning.ActiveDuration = 20.0f;
            }
            if (_tuning.ScanCooldown < 10.0f)
            {
                _tuning.ScanCooldown = 30.0f;
            }
            if (_tuning.CoreRange < 100.0f)
            {
                _tuning.CoreRange = 100.0f;
            }
            if (_tuning.MotionRange < 100.0f)
            {
                _tuning.MotionRange = 100.0f;
            }
        }

        private void Awake()
        {
            EnsureTuningDefaults();
            _switchModeAction = new InputAction("ScannerSwitchMode", InputActionType.Button);
            _switchModeAction.AddBinding("<Mouse>/rightButton");
        }

        public bool IsLocalControllingPlayer()
        {
            if (Object == null || !Object.IsValid) return true;
            if (Object.HasInputAuthority) return true;
            if (Object.HasStateAuthority && !Object.InputAuthority.IsValid) return true;
            return false;
        }

        private void OnEnable()
        {
            EnsureTuningDefaults();
            if (IsLocalControllingPlayer())
            {
                _switchModeAction?.Enable();
            }
        }

        private void OnDisable()
        {
            _switchModeAction?.Disable();

            if (IsLocalControllingPlayer())
            {
                EchoProtocol.UI.HUD.HUDFieldScanner.Instance?.SetVisible(false);
            }
        }

        public override void Spawned()
        {
            V02LastScan = null;
            if (Object.HasStateAuthority && !global::EchoProtocol.Networking.NetworkBootstrap.IsHostMigrationResumeActive)

            {
                CurrentMode = FieldScannerMode.Core;
                ScanPulseOrdinal = 0;
            }
            _localMode = NetworkMode;

            if (IsLocalControllingPlayer())
            {
                _switchModeAction?.Enable();
            }
            else
            {
                _switchModeAction?.Disable();
            }
        }

        public override void Despawned(NetworkRunner runner, bool hasState)
        {
            _hadLocalControl = false;
            V02LastScan = null;
            _switchModeAction?.Disable();
            ClearLocalResult();

            if (IsLocalControllingPlayer())
            {
                EchoProtocol.UI.HUD.HUDFieldScanner.Instance?.SetVisible(false);
            }
        }

        private void OnDestroy()
        {
            _switchModeAction?.Dispose();
        }

        private void Update()
        {
            if (_localActiveScanTimer > 0f)
            {
                _localActiveScanTimer -= Time.deltaTime;
                if (_localActiveScanTimer <= 0f)
                {
                    _localActiveScanTimer = 0f;
                    ClearLocalResult();
                }
            }
            else if (_localCooldownTimer > 0f)
            {
                _localCooldownTimer -= Time.deltaTime;
                if (_localCooldownTimer <= 0f)
                {
                    _localCooldownTimer = 0f;
                }
            }

            if (_hasLocalActiveResult)
            {
                _localResultTimer -= Time.deltaTime;
                if (_localResultTimer <= 0f)
                {
                    ClearLocalResult();
                }
            }

            bool isLocal = IsLocalControllingPlayer();
            if (isLocal != _hadLocalControl)
            {
                _hadLocalControl = isLocal;
                if (isLocal)
                {
                    if (Object != null && Object.IsValid) HandleModeChanged();
                    _switchModeAction?.Enable();
                }
                else
                {
                    _switchModeAction?.Disable();
                    ClearLocalResult();
                }
            }
            if (isLocal)
            {
                bool equipped = CanUseScannerLocally();
                var hud = EchoProtocol.UI.HUD.HUDFieldScanner.EnsureInstance();
                if (hud != null)
                {
                    hud.BindScanner(this);
                    hud.SetVisible(equipped);
                }
            }

            if (!isLocal)
            {
                return;
            }

            if (!CanUseScannerLocally())
            {
                if (_hasLocalActiveResult) ClearLocalResult();
                return;
            }

            if (IsCarryingCore())
            {
                if (_hasLocalActiveResult) ClearLocalResult();
                return;
            }

            // Realtime continuous scanning ONLY while scanner is actively activated (10s window, 20Hz updates)
            if (IsScanActive)
            {
                _realtimeScanTimer -= Time.deltaTime;
                if (_realtimeScanTimer <= 0f)
                {
                    _realtimeScanTimer = 0.05f;
                    PerformRealtimeScan();
                }
            }
            else
            {
                if (_hasLocalActiveResult)
                {
                    ClearLocalResult();
                }
            }

            if (_switchModeAction != null && _switchModeAction.WasPerformedThisFrame())
            {
                RequestToggleMode();
            }
        }

        private void PerformRealtimeScan()
        {
            _salvageCargoHits.Clear();
            LastRadarSampleTime = Time.time;
            Vector3 origin = transform.position;
            Vector3 forward = transform.forward;
            Camera mainCam = Camera.main;
            if (mainCam != null)
            {
                // Align scanning orientation with player camera view for intuitive radar tracking
                forward = mainCam.transform.forward;
            }

            if (IsAlienHuntMode || CurrentMode == FieldScannerMode.Core)
            {
                var coreCandidates = CollectCoreCandidates(CurrentMode);
                var result = FieldScannerCoreDetector.Evaluate(
                    origin,
                    forward,
                    coreCandidates,
                    Tuning, radarOffsets: _radarOffsets,
                    observedCandidate: EchoProtocol.Salvage.SalvageSite.IsActive ? RecordSalvageCargoHit : null);

                _lastLocalCoreResult = result;
                _lastLocalMotionResult = MotionScanResult.Empty;
                _hasLocalActiveResult = true;
                _localResultTimer = 1.0f;
            }
            else
            {
                var motionTargets = CollectMotionTargets();
                var result = FieldScannerMotionDetector.Evaluate(
                    origin,
                    forward,
                    motionTargets,
                    Tuning, _radarOffsets);

                _lastLocalMotionResult = result;
                _lastLocalCoreResult = CoreScanResult.Empty;
                _hasLocalActiveResult = true;
                _localResultTimer = 1.0f;
            }
        }

        public bool IsScannerEquipped()
        {
            if (EchoProtocol.Salvage.SalvageSite.IsActive)
            {
                var run = EchoProtocol.Salvage.SalvageRunState.Instance;
                var state = GetComponent<LobbyPlayerState>();
                if (run == null || state == null || state.Object == null || !state.Object.IsValid) return false;
                int seat = run.Seat(state.Object.InputAuthority);
                return seat >= 0 && run.Crew[seat].ScannerOpen;
            }
            var lobbyState = GetComponent<LobbyPlayerState>();
            if (lobbyState != null && lobbyState.Object != null && lobbyState.Object.IsValid && lobbyState.ToolId == 1)
            {
                return true;
            }

            var inventory = GetComponent<PlayerInventory>();
            if (inventory != null && inventory.TeamToolSlot != null)
            {
                string id = (inventory.TeamToolSlot.ItemId ?? string.Empty).ToLowerInvariant();
                string name = (inventory.TeamToolSlot.DisplayName ?? string.Empty).ToLowerInvariant();
                return id.Contains("scan") || name.Contains("scan");
            }

            return false;
        }

        public bool IsCarryingCore()
        {
            if (!EchoProtocol.Salvage.SalvageRunState.AllowsSprint(gameObject)) return true;
            if (EchoProtocol.Networking.AlienHuntMission.IsCarrying(gameObject)) return true;
            var lobbyState = GetComponent<LobbyPlayerState>();
            if (lobbyState != null && lobbyState.Object != null && lobbyState.Object.IsValid && lobbyState.CarriedCoreId.IsValid)
            {
                return true;
            }

            var carrier = GetComponent<PlayerEnergyCoreCarrier>();
            if (carrier != null && carrier.IsCarrying)
            {
                return true;
            }

            return false;
        }

        public bool CanUseScannerLocally()
        {
            if (!IsLocalControllingPlayer() || !IsScannerEquipped() || IsCarryingCore()
                || PlayerInteractionControlLock.IsGameplayInputBlocked(gameObject)) return false;
            return CanUseScannerAuthoritative();
        }

        public void ResetForMatchAuthoritative()
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority) return;
            ScanCooldownTimer = TickTimer.None;
            NetworkScanPulseOrdinal = 0;
            _localActiveScanTimer = 0f;
            _localCooldownTimer = 0f;
            V02LastScan = null;

            ClearLocalResult();
        }

        private bool CanUseScannerAuthoritative()
        {
            if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Lobby") return false;
            var state = GetComponent<LobbyPlayerState>();
            if (state != null && state.Object != null && state.Object.IsValid && !state.IsGameplayPlayer) return false;
            if (NetworkPlayerFlashlight.IsResonating(gameObject)) return false;
            if (!IsScannerEquipped() || IsCarryingCore()) return false;
            var life = GetComponent<NetworkPlayerLifeState>();
            if (life != null && life.Object != null && life.Object.IsValid && !life.CanInitiateAction) return false;
            var down = GetComponent<PlayerDownState>();
            return down == null || (!down.IsDowned && !down.IsEliminated);
        }

        private static bool IsValidMode(FieldScannerMode mode) => mode == FieldScannerMode.Core || mode == FieldScannerMode.Motion;

        public bool RequestScan()
        {
            if (!CanUseScannerLocally())
            {
                return false;
            }

            if (IsCarryingCore())
            {
                return false;
            }

            if (!IsCooldownReady || IsScanActive)
            {
                return false;
            }

            var lifeState = GetComponent<NetworkPlayerLifeState>();
            if (lifeState != null && lifeState.Object != null && lifeState.Object.IsValid && !lifeState.CanInitiateAction)
            {
                return false;
            }

            if (Object != null && Object.IsValid && Runner != null && Runner.IsRunning)
            {
                if (Object.HasInputAuthority)
                {
                    RpcRequestScan(CurrentMode, NextSequence());
                    return true;
                }
                else if (!Object.HasStateAuthority)
                {
                    return false;
                }
            }

            return ExecuteScanLocally(CurrentMode);
        }

        public bool RequestToggleMode()
        {
            FieldScannerMode nextMode = CurrentMode == FieldScannerMode.Core
                ? FieldScannerMode.Motion
                : FieldScannerMode.Core;
            bool ok = RequestSetMode(nextMode);
            if (ok && IsScanActive)
            {
                _realtimeScanTimer = 0f;
                PerformRealtimeScan();
            }
            return ok;
        }

        public bool RequestSetMode(FieldScannerMode newMode)
        {
            if (!IsValidMode(newMode) || !CanUseScannerLocally())
            {
                return false;
            }

            if (Object != null && Object.IsValid && Runner != null && Runner.IsRunning)
            {
                if (Object.HasInputAuthority)
                {
                    RpcRequestSetMode(newMode);
                }
                else if (!Object.HasStateAuthority)
                {
                    return false;
                }
            }

            CurrentMode = newMode;
            ClearLocalResult();
            LocalModeChanged?.Invoke(CurrentMode);
            AnyModeChanged?.Invoke(this, CurrentMode);
            return true;
        }

        private bool ExecuteScanLocally(FieldScannerMode requestedMode)
        {
            _localActiveScanTimer = _tuning.ActiveDuration;
            _localCooldownTimer = IsDebugGodModeActive
                ? 0f
                : _tuning.ScanCooldown;
            ScanPulseOrdinal++;
            AnyScanPulseTriggered?.Invoke(this);

            PerformRealtimeScan();

            if (IsAlienHuntMode || requestedMode == FieldScannerMode.Core)
            {
                LocalCoreResultReceived?.Invoke(_lastLocalCoreResult);
            }
            else
            {
                LocalMotionResultReceived?.Invoke(_lastLocalMotionResult);
            }

            return true;
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestSetMode(FieldScannerMode newMode, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out _))
            {
                return;
            }

            if (!IsValidMode(newMode) || !CanUseScannerAuthoritative())
            {
                return;
            }

            CurrentMode = newMode;
            AnyModeChanged?.Invoke(this, CurrentMode);
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestScan(FieldScannerMode requestedMode, uint sequence, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester))
            {
                return;
            }

            if (!IsValidMode(requestedMode) || !CanUseScannerAuthoritative()
                || !IsCooldownReady || IsScanActive || sequence <= _lastProcessedSequence)
            {
                return;
            }

            var lifeState = GetComponent<NetworkPlayerLifeState>();
            if (lifeState != null && lifeState.Object != null && lifeState.Object.IsValid && !lifeState.CanInitiateAction)
            {
                return;
            }

            CurrentMode = requestedMode;
            // Active time and cooldown are accepted only by State Authority.
            float totalDuration = IsDebugGodModeActive
                ? Tuning.ActiveDuration
                : Tuning.ActiveDuration + Tuning.ScanCooldown;
            ScanCooldownTimer = TickTimer.CreateFromSeconds(Runner, totalDuration);
            ScanPulseOrdinal++;
            AnyScanPulseTriggered?.Invoke(this);

            MatchAuthorityRuntime.Instance?.RecordTeamToolUsed(
                requester,
                $"player:{Object.Id}:tool:FIELD_SCANNER:{sequence}",
                "FIELD_SCANNER");

            // Authoritative electronic noise
            HostRuntimeNoiseService.EnsureExists(MatchAuthorityRuntime.Instance)
                ?.TryAccept(
                    requester,
                    RuntimeNoiseType.FIELD_SCANNER,
                    RuntimeNoiseSourceOccurrenceKey.ForTeamTool(Object.Id.ToString(), "FIELD_SCANNER", sequence),
                    transform.position,
                    out _);

            if (sequence > _lastProcessedSequence) _lastProcessedSequence = sequence;

            // Compute authoritative result
            if (IsAlienHuntMode || requestedMode == FieldScannerMode.Core)
            {
                var coreCandidates = CollectCoreCandidates(requestedMode);
                var occlusion = new Dictionary<int, bool>();

                var result = FieldScannerCoreDetector.Evaluate(
                    transform.position,
                    transform.forward,
                    coreCandidates,
                    Tuning, observedCandidate: (candidate, blocked) => occlusion[candidate.TargetId] = blocked);
                V02LastScan = CaptureV02Scan(sequence, requestedMode, coreCandidates.Select(c =>
                    ScanCandidate(c.TargetId, SourceComponent(c), c.WorldPosition, c.IsAvailableInWorld, false, 0,
                        occlusion.TryGetValue(c.TargetId, out var blocked) && blocked)).ToArray(),
                    result.HasTarget ? new[] { result.TargetId } : Array.Empty<int>());
                if (V02LastScan != null) MatchAuthorityRuntime.Instance?.CaptureV02ScannerWorld();

                RpcReceiveCoreResult(
                    requester,
                    V02LastScan?.Sequence ?? 0,
                    result.HasTarget,
                    (int)result.SignalBars,
                    (int)result.Direction,
                    result.RawDistance,
                    result.SignalScore,
                    result.TargetId);
            }
            else
            {
                var motionTargets = CollectMotionTargets();
                var result = FieldScannerMotionDetector.Evaluate(
                    transform.position,
                    transform.forward,
                    motionTargets,
                    Tuning);

                var b0 = result.GetBlip(0);
                var b1 = result.GetBlip(1);
                var b2 = result.GetBlip(2);
                V02LastScan = CaptureV02Scan(sequence, requestedMode, motionTargets.Select(c =>
                    ScanCandidate(c.TargetId, c is Component component ? component : (c as StalkerMotionScannableAdapter)?.Source,
                        c.WorldPosition, c.IsActiveTarget, c.IsMoving, c.CurrentSpeed, false)).ToArray(),
                    new[] { b0, b1, b2 }.Where(b => b.IsValid).Select(b => b.TargetId).ToArray());
                if (V02LastScan != null) MatchAuthorityRuntime.Instance?.CaptureV02ScannerWorld();

                RpcReceiveMotionResult(
                    requester,
                    V02LastScan?.Sequence ?? 0,
                    result.HasMotion,
                    result.BlipCount,
                    b0.IsValid, (int)b0.Direction, (int)b0.Intensity, b0.Distance, b0.TargetId,
                    b1.IsValid, (int)b1.Direction, (int)b1.Intensity, b1.Distance, b1.TargetId,
                    b2.IsValid, (int)b2.Direction, (int)b2.Intensity, b2.Distance, b2.TargetId);
            }
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
        private void RpcReceiveCoreResult(
            [RpcTarget] PlayerRef targetPlayer,
            uint sequence,
            bool hasTarget,
            int signalBars,
            int direction,
            float distance,
            float score,
            int targetId)
        {
            _lastLocalCoreResult = new CoreScanResult
            {
                HasTarget = hasTarget,
                SignalBars = (ScannerSignalStrength)signalBars,
                Direction = (RelativeDirectionSector)direction,
                RawDistance = distance,
                SignalScore = score,
                TargetId = targetId
            };
            _lastLocalMotionResult = MotionScanResult.Empty;
            _hasLocalActiveResult = true;
            _localResultTimer = _tuning.ResultLifetime;

            LocalCoreResultReceived?.Invoke(_lastLocalCoreResult);
            if (sequence != 0 && EchoProtocol.UI.HUD.HUDFieldScanner.Instance != null && EchoProtocol.UI.HUD.HUDFieldScanner.Instance.isActiveAndEnabled)
                RpcAcknowledgeScan(sequence);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
        private void RpcReceiveMotionResult(
            [RpcTarget] PlayerRef targetPlayer,
            uint sequence,
            bool hasMotion,
            int blipCount,
            bool b0Valid, int b0Dir, int b0Int, float b0Dist, int b0Id,
            bool b1Valid, int b1Dir, int b1Int, float b1Dist, int b1Id,
            bool b2Valid, int b2Dir, int b2Int, float b2Dist, int b2Id)
        {
            MotionScanResult result = new MotionScanResult
            {
                HasMotion = hasMotion,
                BlipCount = blipCount,
                Blip0 = new MotionBlip { IsValid = b0Valid, Direction = (RelativeDirectionSector)b0Dir, Intensity = (MotionBlipIntensity)b0Int, Distance = b0Dist, TargetId = b0Id },
                Blip1 = new MotionBlip { IsValid = b1Valid, Direction = (RelativeDirectionSector)b1Dir, Intensity = (MotionBlipIntensity)b1Int, Distance = b1Dist, TargetId = b1Id },
                Blip2 = new MotionBlip { IsValid = b2Valid, Direction = (RelativeDirectionSector)b2Dir, Intensity = (MotionBlipIntensity)b2Int, Distance = b2Dist, TargetId = b2Id }
            };

            _lastLocalMotionResult = result;
            _lastLocalCoreResult = CoreScanResult.Empty;
            _hasLocalActiveResult = true;
            _localResultTimer = _tuning.ResultLifetime;

            LocalMotionResultReceived?.Invoke(_lastLocalMotionResult);
            if (sequence != 0 && EchoProtocol.UI.HUD.HUDFieldScanner.Instance != null && EchoProtocol.UI.HUD.HUDFieldScanner.Instance.isActiveAndEnabled)
                RpcAcknowledgeScan(sequence);
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcAcknowledgeScan(uint sequence, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out _) || V02LastScan == null || V02LastScan.Sequence != sequence ||
                MatchAuthorityRuntime.Instance == null || !MatchAuthorityRuntime.Instance.V02CollectToolOutcomes ||
                MatchAuthorityRuntime.Instance.MatchId != V02LastScan.MatchId || MatchAuthorityRuntime.Instance.V02CurrentSourcePhase != V02LastScan.PhaseName ||
                Runner.Tick.Raw - V02LastScan.Tick > Runner.TickRate * Tuning.ActiveDuration) return;
            if (!V02LastScan.Presented) { V02LastScan.Presented = true; V02LastScan.PresentedTick = Runner.Tick.Raw; }
        }

        private AEDV02ScanSource CaptureV02Scan(uint sequence, FieldScannerMode mode, AEDV02ScanCandidate[] candidates, int[] results)
        {
            var authority = MatchAuthorityRuntime.Instance;
            if (authority == null || !authority.V02CollectToolOutcomes) return null;
            return new AEDV02ScanSource { MatchId = authority != null ? authority.MatchId : Guid.Empty,
                Sequence = sequence, Occurrence = $"player:{Object.Id}:tool:FIELD_SCANNER:{sequence}",
                Tick = Runner.Tick.Raw, PhaseName = authority != null ? authority.V02CurrentSourcePhase : string.Empty, Mode = mode.ToString(),
                Range = mode == FieldScannerMode.Core ? Tuning.CoreRange : Tuning.MotionRange, MaxTargets = mode == FieldScannerMode.Core ? 1 : _tuning.MaxMotionTargets,
                MovingThreshold = _tuning.MovingSpeedThreshold, OcclusionMultiplier = _tuning.OccludedSignalMultiplier,
                X = transform.position.x, Y = transform.position.y, Z = transform.position.z, Candidates = candidates, ResultIds = results };
        }

        private static Component SourceComponent(ICoreScanCandidate candidate) => candidate is NetworkPickupItemCandidateAdapter core ? core.Source :
            candidate is ObjectiveScanCandidateAdapter objective ? objective.Source : candidate is Zone3FuelCellScanCandidateAdapter fuel ? fuel.Source :
            candidate is EnergyCorePickupCandidateAdapter pickup ? pickup.Source : null;

        private static AEDV02ScanCandidate ScanCandidate(int id, Component source, Vector3 position, bool available, bool moving, float speed, bool occluded)
        {
            var stalker = source != null ? source.GetComponentInParent<EchoProtocol.AI.Stalker.StalkerController>() : null;
            var network = stalker != null ? stalker.GetComponent<NetworkObject>() : source != null ? source.GetComponent<NetworkObject>() : null;
            return new AEDV02ScanCandidate { LocalId = id,
                Identity = network != null && network.IsValid ? network.Id.ToString() : source != null ? AEDV02SceneSource.MarkerId(source.transform) : string.Empty,
                Kind = source != null && source.GetComponentInParent<EchoProtocol.AI.Stalker.StalkerController>() != null ? "Stalker" :
                    source is NetworkPickupItem || source is EnergyCorePickup ? "Core" : source is Zone3FuelCell ? "Fuel" : "Objective",
                Available = available, Moving = moving, Speed = speed, Occluded = occluded, X = position.x, Y = position.y, Z = position.z };
        }

        public AEDV02ScanCandidate[] ReadV02WorldTargets()
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority) return Array.Empty<AEDV02ScanCandidate>();
            return CollectCoreCandidates(CurrentMode).Select(c => ScanCandidate(c.TargetId, SourceComponent(c), c.WorldPosition, c.IsAvailableInWorld, false, 0, false))
                .Concat(CollectMotionTargets().Select(c => ScanCandidate(c.TargetId, c is Component component ? component : (c as StalkerMotionScannableAdapter)?.Source,
                    c.WorldPosition, c.IsActiveTarget, c.IsMoving, c.CurrentSpeed, false))).ToArray();
        }

        private void ClearLocalResult()
        {
            _radarOffsets.Clear();
            _salvageCargoHits.Clear();
            _hasLocalActiveResult = false;
            _localResultTimer = 0f;
            _lastLocalCoreResult = CoreScanResult.Empty;
            _lastLocalMotionResult = MotionScanResult.Empty;
            LocalScanCleared?.Invoke();
        }

        private void HandleModeChanged()
        {
            if (Object != null && Object.IsValid)
            {
                _localMode = NetworkMode;
            }
            ClearLocalResult();
            LocalModeChanged?.Invoke(CurrentMode);
            AnyModeChanged?.Invoke(this, CurrentMode);
        }

        private void HandlePulseTriggered()
        {
            if (Object != null && Object.IsValid)
            {
                _localScanPulseOrdinal = NetworkScanPulseOrdinal;
            }
            AnyScanPulseTriggered?.Invoke(this);
        }

        private uint NextSequence()
        {
            _nextSequence++;
            if (_nextSequence == 0) _nextSequence = 1;
            return _nextSequence;
        }

        private bool TryResolveRequester(PlayerRef rpcSource, out PlayerRef effectiveRequester)
        {
            if (Object == null)
            {
                effectiveRequester = PlayerRef.None;
                return false;
            }

            return RpcRequesterResolver.TryResolveEffectiveRequester(
                rpcSource,
                Object.InputAuthority,
                Object.HasStateAuthority,
                Object.HasInputAuthority,
                out effectiveRequester);
        }

        private List<ICoreScanCandidate> CollectCoreCandidates(
            FieldScannerMode mode)
        {
            List<ICoreScanCandidate> candidates =
                new List<ICoreScanCandidate>();

            if (EchoProtocol.Salvage.SalvageSite.IsActive)
            {
                var run = EchoProtocol.Salvage.SalvageRunState.Instance;
                if (run != null) foreach (var item in run.WorldItems.Values) if (item != null) candidates.Add(item);
                return candidates;
            }

            if (IsAlienHuntMode)
            {
                var mission = AlienHuntMission.Instance;

                if (!mission.Ready || mission.Completed ||
                    mission.Actors == null)
                    return candidates;

                HuntKind targetKind = mode == FieldScannerMode.Core
                    ? HuntKind.Jerrycan
                    : HuntKind.Meat;

                foreach (var actor in mission.Actors)
                {
                    if (actor == null ||
                        !actor.gameObject.activeInHierarchy ||
                        actor.Kind != targetKind)
                        continue;

                    var state = mission.Read(actor.Index);

                    bool claimed = state.Stage == 2 &&
                        mission.IsBaitClaimed(actor.Index);

                    if (!IsHuntTargetAvailable(
                            targetKind, state, claimed))
                        continue;

                    candidates.Add(
                        new ObjectiveScanCandidateAdapter(actor));
                }

                return candidates;
            }

            var match = NetworkMatchState.Instance;

            if (match != null
                && match.Object != null
                && match.Object.IsValid)
            {
                if (match.CurrentPhase == NetworkMatchPhase.Zone2Objective)
                {
                    CollectZone2Targets(candidates);
                    return candidates;
                }

                if (match.CurrentPhase == NetworkMatchPhase.Zone3FindFrigate)
                {
                    CollectZone3FrigateTarget(candidates);
                    return candidates;
                }

                if (match.CurrentPhase == NetworkMatchPhase.Zone3PushFrigate)
                {
                    CollectZone3FuelTargets(candidates);
                    return candidates;
                }
            }
            else
            {
                var flow = FindAnyObjectByType<MatchFlowController>();

                if (flow != null)
                {
                    if (flow.Phase == MatchPhase.SecurityHold
                        || flow.Phase == MatchPhase.PowerPuzzle)
                    {
                        CollectZone2Targets(candidates);
                        return candidates;
                    }

                    if (flow.Phase == MatchPhase.Zone3FindFrigate)
                    {
                        CollectZone3FrigateTarget(candidates);
                        return candidates;
                    }

                    if (flow.Phase == MatchPhase.Zone3PushFrigate)
                    {
                        CollectZone3FuelTargets(candidates);
                        return candidates;
                    }
                }
            }

            NetworkPickupItem[] networkItems =
                FindObjectsByType<NetworkPickupItem>(
                    FindObjectsInactive.Exclude);

            for (int i = 0; i < networkItems.Length; i++)
            {
                var item = networkItems[i];

                if (item != null)
                {
                    candidates.Add(
                        new NetworkPickupItemCandidateAdapter(item));
                }
            }

            if (candidates.Count == 0)
            {
                EnergyCorePickup[] pickups =
                    FindObjectsByType<EnergyCorePickup>(
                        FindObjectsInactive.Exclude);

                for (int i = 0; i < pickups.Length; i++)
                {
                    if (pickups[i] != null)
                    {
                        candidates.Add(
                            new EnergyCorePickupCandidateAdapter(
                                pickups[i]));
                    }
                }
            }

            return candidates;
        }

        private static bool IsHuntTargetAvailable(
            HuntKind kind,
            HuntEntityState state,
            bool baitClaimed)
        {
            return state.Carrier.IsNone &&
                (state.Stage == 0 ||
                 (kind == HuntKind.Meat &&
                  state.Stage == 2 &&
                  !baitClaimed));
        }

        private static void CollectZone2Targets(
            List<ICoreScanCandidate> candidates)
        {
            var zone2 = Zone2MissionDirector.Instance;

            if (zone2 == null)
            {
                return;
            }

            switch (zone2.CurrentStage)
            {
                case Zone2MissionStage.FindSecurityTerminal:
                    AddObjectiveCandidate(candidates, zone2.SecurityTerminal);
                    break;

                case Zone2MissionStage.RepairRelays:
                    AddRelayIfIncomplete(candidates, zone2, RelaySlot.RelayA_1, zone2.RelayA1);
                    AddRelayIfIncomplete(candidates, zone2, RelaySlot.RelayA_2, zone2.RelayA2);
                    AddRelayIfIncomplete(candidates, zone2, RelaySlot.RelayB_1, zone2.RelayB1);
                    AddRelayIfIncomplete(candidates, zone2, RelaySlot.RelayB_2, zone2.RelayB2);
                    break;

                case Zone2MissionStage.SecurityHoldReady:
                case Zone2MissionStage.SecurityHold:
                    AddObjectiveCandidate(candidates, zone2.SecurityTerminal);
                    break;
            }
        }

        private static void AddRelayIfIncomplete(
            List<ICoreScanCandidate> candidates,
            Zone2MissionDirector zone2,
            RelaySlot slot,
            Component relay)
        {
            if (zone2 == null || relay == null)
            {
                return;
            }

            int mask = 1 << (int)slot;
            if ((zone2.RelayCompletionMask & mask) != 0)
            {
                return;
            }

            AddObjectiveCandidate(candidates, relay);
        }

        private static void CollectZone3FrigateTarget(
            List<ICoreScanCandidate> candidates)
        {
            var flooded = FloodedMapMission.Instance;
            if (flooded != null)
            {
                AddObjectiveCandidate(candidates, flooded.ChargeTarget);
                return;
            }

            var zone3 = Zone3MissionDirector.Instance;
            if (zone3 == null || zone3.Frigate == null)
            {
                return;
            }

            AddObjectiveCandidate(candidates, zone3.Frigate);
        }

        private static Component ResolveFloodedPushTarget(FloodedMapMission flooded, bool arrived)
        {
            return arrived && flooded.ExitTarget != null ? flooded.ExitTarget : flooded.Escort;
        }

        private static void CollectZone3FuelTargets(
            List<ICoreScanCandidate> candidates)
        {
            var flooded = FloodedMapMission.Instance;
            if (flooded != null)
            {
                var match = NetworkMatchState.Instance;
                AddObjectiveCandidate(candidates, ResolveFloodedPushTarget(flooded,
                    match != null && match.FloodedEscortArrived));
                return;
            }

            Zone3FuelCell[] cells = FindObjectsByType<Zone3FuelCell>(FindObjectsInactive.Exclude);

            for (int i = 0; i < cells.Length; i++)
            {
                Zone3FuelCell cell = cells[i];
                if (cell == null || !cell.IsAvailable || cell.IsCarried)
                {
                    continue;
                }

                candidates.Add(new Zone3FuelCellScanCandidateAdapter(cell));
            }
        }

        private static void AddObjectiveCandidate(
            List<ICoreScanCandidate> candidates,
            Component target)
        {
            if (target != null)
            {
                candidates.Add(
                    new ObjectiveScanCandidateAdapter(target));
            }
        }

        private List<IMotionScannable> CollectMotionTargets()
        {
            List<IMotionScannable> targets = new List<IMotionScannable>();

            // 1. Registered IMotionScannables
            var active = MotionScannableTarget.ActiveTargets;
            for (int i = 0; i < active.Count; i++)
            {
                if (active[i] is Component targetComponent
                    && targetComponent.GetComponentInParent<EchoProtocol.AI.Stalker.StalkerController>() != null
                    && active[i].IsActiveTarget)
                {
                    targets.Add(active[i]);
                }
            }

            // 2. Fallback for Stalkers without MotionScannableTarget component attached
            if (targets.Count == 0)
            {
                var stalkers = FindObjectsByType<EchoProtocol.AI.Stalker.StalkerController>(FindObjectsInactive.Exclude);
                for (int i = 0; i < stalkers.Length; i++)
                {
                    if (stalkers[i] != null && stalkers[i].gameObject.activeInHierarchy)
                    {
                        targets.Add(new StalkerMotionScannableAdapter(stalkers[i]));
                    }
                }
            }

            if (EchoProtocol.Salvage.SalvageSite.IsActive)
            {
                var run = EchoProtocol.Salvage.SalvageRunState.Instance;
                if (run != null && run.Object != null && run.Object.IsValid && run.Runner == Runner)
                {
                    foreach (var id in run.EnemyIds)
                        if (id.IsValid && Runner.TryFindObject(id, out var enemy)
                            && enemy.TryGetComponent<EchoProtocol.AI.Minions.CreepMinionRuntime>(out var minion))
                            targets.Add(new SalvageMinionMotionTarget(minion));
                }
            }
            return targets;
        }

        private sealed class SalvageMinionMotionTarget : IMotionScannable
        {
            private readonly EchoProtocol.AI.Minions.CreepMinionRuntime _minion;
            public SalvageMinionMotionTarget(EchoProtocol.AI.Minions.CreepMinionRuntime minion) => _minion = minion;
            public int TargetId => _minion.Object.Id.GetHashCode();
            public Vector3 WorldPosition => _minion.transform.position;
            public bool IsActiveTarget => _minion != null && _minion.isActiveAndEnabled && _minion.Object != null && _minion.Object.IsValid;
            public bool IsMoving => IsActiveTarget && _minion.IsMoving;
            public float CurrentSpeed => IsMoving ? 1f : 0f;
        }

        private sealed class NetworkPickupItemCandidateAdapter : ICoreScanCandidate
        {
            private readonly NetworkPickupItem _item;
            public Component Source => _item;

            public NetworkPickupItemCandidateAdapter(NetworkPickupItem item)
            {
                _item = item;
            }

            public int TargetId => _item != null ? _item.gameObject.GetHashCode() : 0;
            public Vector3 WorldPosition => _item != null ? _item.transform.position : Vector3.zero;

            public bool IsAvailableInWorld
            {
                get
                {
                    if (_item == null || !_item.gameObject.activeInHierarchy) return false;
                    // Only Available or Dropped states, not Carried, not Placed
                    return (_item.State == NetworkItemState.Available || _item.State == NetworkItemState.Dropped)
                        && !_item.PlacedSectorId.IsValid
                        && _item.Holder == PlayerRef.None;
                }
            }
        }

        private sealed class ObjectiveScanCandidateAdapter
            : ICoreScanCandidate
        {
            private readonly Component _target;
            public Component Source => _target;

            public ObjectiveScanCandidateAdapter(
                Component target)
            {
                _target = target;
            }

            public int TargetId =>
                _target != null
                    ? _target.GetEntityId().GetHashCode()
                    : 0;

            public Vector3 WorldPosition
            {
                get
                {
                    if (_target == null)
                    {
                        return Vector3.zero;
                    }

                    Collider collider =
                        _target.GetComponent<Collider>();

                    return collider != null
                        ? collider.bounds.center
                        : _target.transform.position;
                }
            }

            public bool IsAvailableInWorld =>
                _target != null
                && _target.gameObject.activeInHierarchy;
        }

        private sealed class Zone3FuelCellScanCandidateAdapter : ICoreScanCandidate
        {
            private readonly Zone3FuelCell _cell;
            public Component Source => _cell;

            public Zone3FuelCellScanCandidateAdapter(Zone3FuelCell cell)
            {
                _cell = cell;
            }

            public int TargetId =>
                _cell != null
                    ? _cell.GetEntityId().GetHashCode()
                    : 0;

            public Vector3 WorldPosition
            {
                get
                {
                    if (_cell == null)
                    {
                        return Vector3.zero;
                    }

                    Collider collider = _cell.GetComponent<Collider>();
                    return collider != null
                        ? collider.bounds.center
                        : _cell.transform.position;
                }
            }

            public bool IsAvailableInWorld =>
                _cell != null
                && _cell.gameObject.activeInHierarchy
                && _cell.IsAvailable
                && !_cell.IsCarried;
        }

        private sealed class EnergyCorePickupCandidateAdapter : ICoreScanCandidate
        {
            private readonly EnergyCorePickup _pickup;

            public EnergyCorePickupCandidateAdapter(EnergyCorePickup pickup)
            {
                _pickup = pickup;
            }

            public int TargetId => _pickup != null ? _pickup.gameObject.GetHashCode() : 0;
            public Component Source => _pickup;
            public Vector3 WorldPosition => _pickup != null ? _pickup.transform.position : Vector3.zero;
            public bool IsAvailableInWorld => _pickup != null && _pickup.gameObject.activeInHierarchy;
        }

        private sealed class StalkerMotionScannableAdapter : IMotionScannable
        {
            public Component Source => _stalker;
            private readonly EchoProtocol.AI.Stalker.StalkerController
                _stalker;

            private readonly UnityEngine.AI.NavMeshAgent
                _agent;

            private readonly
                EchoProtocol.AI.Stalker.Networking.StalkerFusionRuntime
                _fusionRuntime;

            public StalkerMotionScannableAdapter(
                EchoProtocol.AI.Stalker.StalkerController stalker)
            {
                _stalker = stalker;

                _agent =
                    stalker != null
                        ? stalker.GetComponent<
                            UnityEngine.AI.NavMeshAgent>()
                        : null;

                _fusionRuntime =
                    stalker != null
                        ? stalker.GetComponent<
                            EchoProtocol.AI.Stalker.Networking
                                .StalkerFusionRuntime>()
                        : null;
            }

            public int TargetId => _stalker != null ? _stalker.gameObject.GetHashCode() : 0;
            public Vector3 WorldPosition => _stalker != null ? _stalker.transform.position : Vector3.zero;
            public float CurrentSpeed => _stalker != null && _stalker.HasAuthoritativeLocomotion
                ? _stalker.AuthoritativeMoveSpeed
                : _agent != null && _agent.enabled && _agent.isOnNavMesh ? _agent.velocity.magnitude : 0f;
            public bool IsMoving =>
                IsThreatMotionState()
                || CurrentSpeed >= 0.2f;

            private bool IsThreatMotionState()
            {
                if (_stalker == null)
                {
                    return false;
                }

                EchoProtocol.AI.Stalker.StalkerState state;

                if (_fusionRuntime != null
                    && _fusionRuntime.Object != null
                    && _fusionRuntime.Object.IsValid)
                {
                    state =
                        _fusionRuntime.Object.HasStateAuthority
                            ? _stalker.CurrentState
                            : _fusionRuntime
                                .GetReplicatedPresentationState()
                                .SemanticState;
                }
                else
                {
                    state = _stalker.CurrentState;
                }

                return state
                        == EchoProtocol.AI.Stalker.StalkerState.CHASE
                    || state
                        == EchoProtocol.AI.Stalker.StalkerState.ATTACK;
            }
            public bool IsActiveTarget => _stalker != null && _stalker.gameObject.activeInHierarchy;
        }
    }
}
