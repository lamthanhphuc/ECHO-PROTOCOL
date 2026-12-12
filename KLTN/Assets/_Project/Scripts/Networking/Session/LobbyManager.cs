using System;
using EchoProtocol.Diagnostics;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Fusion;
using EchoProtocol.AI.AED;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.Gameplay;
using EchoProtocol.Networking.Authority;
using UnityEngine;

namespace EchoProtocol.Networking
{
    internal static class CloudRejoinGuard
    {
        private static NetworkRunner _failedRunner;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Initialize()
        {
            NetworkRunner.CloudConnectionLostCurrentMode = NetworkRunner.CloudConnectionLostMode.QuickRejoin;
            NetworkRunner.CloudConnectionLost -= OnCloudConnectionLost;
            NetworkRunner.CloudConnectionLost += OnCloudConnectionLost;
            _failedRunner = null;
            Debug.Assert(NetworkRunner.CloudConnectionLostCurrentMode ==
                NetworkRunner.CloudConnectionLostMode.QuickRejoin);
        }

        internal static bool CanStartNewMatch(NetworkRunner runner) =>
            runner != null && runner.IsRunning && runner.IsInSession && runner != _failedRunner;

        private static void OnCloudConnectionLost(NetworkRunner runner, ShutdownReason reason, bool reconnecting)
        {
            if (runner == null || runner != NetworkBootstrap.Instance?.Runner) return;
            if (reconnecting)
                Debug.LogWarning($"[CloudRejoin] Rejoining original session: {reason}.");
            else
            {
                _failedRunner = runner;
                Debug.LogWarning($"[CloudRejoin] Original session unavailable: {reason}. New matches require a new room.");
            }
            UnityEngine.Object.FindAnyObjectByType<LobbyManager>()?.RefreshFromRunner();
        }
    }

    /// <summary>
    /// Projects Fusion's replicated ActivePlayers collection into lobby UI state.
    /// The projection is never used as the authoritative member store.
    /// </summary>
    public sealed class LobbyManager : MonoBehaviour
    {

        public const string GameSceneName = "SciFi";

        [SerializeField] private NetworkBootstrap _bootstrap;
        [SerializeField] private bool _useRemoteFixedBalanceTest;
        private bool _matchStartInProgress;
        private CancellationTokenSource _preMatchCancellation;
        private BackendAdaptiveInputSnapshotProvider _snapshotProvider;
        private Task<bool> _lobbyBindingTask;
        private float _nextLobbyBindingAttempt;
        private bool _lastStartAvailable;
        private MatchDifficulty _lastDifficulty = MatchDifficulty.Normal;
        public bool IsStartingMatch => _matchStartInProgress;
        private string _localOperatorName = string.Empty;
        private LobbyPlayerState _namedPlayer;

        public string LocalOperatorName => _localOperatorName;

        public bool SetLocalOperatorName(string name)
        {
            var normalized = LobbyPlayerState.NormalizeOperatorName(name);
            if (normalized.Length == 0) return false;
            _localOperatorName = normalized;
            _namedPlayer = null;
            return true;
        }

        private void Update()
        {
            // Player objects can spawn after StartGame completes. Submit once per owned object.
            if (_localOperatorName.Length != 0 && IsInRoom
                && TryGetLocalPlayerState(out var player, false) && player != _namedPlayer
                && player.RequestOperatorName(_localOperatorName))
                _namedPlayer = player;

            var runner = _bootstrap?.Runner;
            bool startAvailable = CanStartInLobby(runner);
            var difficulty = MatchAuthorityRuntime.Instance?.Difficulty ?? MatchDifficulty.Normal;
            if (startAvailable != _lastStartAvailable || difficulty != _lastDifficulty)
            {
                _lastStartAvailable = startAvailable;
                _lastDifficulty = difficulty;
                RefreshFromRunner();
            }
            if (_bootstrap?.State != NetworkSessionState.InLobby
                || !CloudRejoinGuard.CanStartNewMatch(runner) || !runner.IsServer
                || !runner.IsSceneAuthority || !runner.SessionInfo.IsValid
                || _matchStartInProgress || Time.realtimeSinceStartup < _nextLobbyBindingAttempt
                || _lobbyBindingTask is { IsCompleted: false }) return;

            var authority = MatchAuthorityRuntime.EnsureExists(_bootstrap);
            if (authority.IsCompletingMatch || !authority.RequiresFreshHostBinding) return;
            _nextLobbyBindingAttempt = Time.realtimeSinceStartup + 3f;
            _lobbyBindingTask = PrepareLobbyBindingAsync(runner, authority);
        }

        public event Action<RoomInfoViewModel> OnRoomUpdated;
        public event Action<string> OnLobbyError;
        public event Action<LobbySelectionResult> OnSelectionRequestCompleted;

        public RoomInfoViewModel CurrentState { get; private set; } = new RoomInfoViewModel();
        public bool IsInRoom => _bootstrap != null && _bootstrap.HasRunningRunner;

        public bool TrySetDifficulty(MatchDifficulty difficulty)
        {
            var runner = _bootstrap?.Runner;
            if (_bootstrap?.State != NetworkSessionState.InLobby || _bootstrap.IsMatchStartPending
                || _matchStartInProgress || runner == null || !runner.IsRunning || !runner.IsServer
                || !Enum.IsDefined(typeof(MatchDifficulty), difficulty))
                return false;

            if (!_bootstrap.UpdateRoomProperties(new Dictionary<string, SessionProperty>
                {
                    [MatchAuthorityRuntime.MatchDifficultySessionProperty] = difficulty.ToString().ToUpperInvariant()
                }))
                return false;

            MatchAuthorityRuntime.EnsureExists(_bootstrap).RequestDifficulty(difficulty);
            EchoProtocol.UI.LobbySelectionMemory.Write("difficulty", (int)difficulty);
            return true;
        }

        private void Awake()
        {
            if (_bootstrap == null) _bootstrap = FindAnyObjectByType<NetworkBootstrap>();
        }

        private void OnEnable()
        {
            if (_bootstrap == null) _bootstrap = FindAnyObjectByType<NetworkBootstrap>();
            if (_bootstrap == null) return;

            _bootstrap.PlayerJoined += HandlePlayerChanged;
            _bootstrap.PlayerLeft += HandlePlayerChanged;
            _bootstrap.SessionStateChanged += HandleSessionStateChanged;
            LobbyPlayerState.AnyStateChanged += RefreshFromRunner;
            LobbyPlayerState.LocalSelectionRequestCompleted += HandleSelectionResult;
            RefreshFromRunner();
        }

        private void OnDisable()
        {
            if (_bootstrap == null) return;
            _bootstrap.PlayerJoined -= HandlePlayerChanged;
            _bootstrap.PlayerLeft -= HandlePlayerChanged;
            _bootstrap.SessionStateChanged -= HandleSessionStateChanged;
            LobbyPlayerState.AnyStateChanged -= RefreshFromRunner;
            LobbyPlayerState.LocalSelectionRequestCompleted -= HandleSelectionResult;
        }

        public async void CreateRoom(string roomName, int maxPlayers = 4)
        {
            if (!ValidateRoomName(roomName)) return;
            var created = await _bootstrap.CreateRoomAsync(roomName, maxPlayers);
            if (!created) ReportError(_bootstrap.LastError);
        }

        public async void JoinRoom(string roomName)
        {
            if (!ValidateRoomName(roomName)) return;
            var joined = await _bootstrap.JoinRoomAsync(roomName);
            if (!joined) ReportError(_bootstrap.LastError);
        }

        public async void LeaveRoom()
        {
            if (_bootstrap == null || _bootstrap.IsBusy) return;
            ClearPreparedSnapshot();
            await _bootstrap.ShutdownRunnerAsync();
            RefreshFromRunner();
        }

        public void SetReady(bool isReady)
        {
            if (!IsInRoom)
            {
                ReportError("Cannot set ready - not connected to a room.");
                return;
            }

            var runner = _bootstrap.Runner;
            if (!runner.TryGetPlayerObject(runner.LocalPlayer, out var playerObject)
                || !playerObject.TryGetComponent<LobbyPlayerState>(out var playerState))
            {
                ReportError("Local lobby player state is not available yet.");
                return;
            }

            if (!playerState.RequestReady(isReady))
            {
                ReportError("Ready request rejected: local player does not own this network object.");
            }
        }

        public bool RequestTeam(int teamId)
        {
            if (!TryGetLocalPlayerState(out var state)) return false;
            return state.RequestTeam(teamId);
        }

        public bool RequestTool(int toolId)
        {
            if (!TryGetLocalPlayerState(out var state)) return false;
            return state.RequestTool(toolId);
        }

        public bool TryGetLocalPlayerState(out LobbyPlayerState state, bool reportError = true)
        {
            state = null;
            var runner = _bootstrap?.Runner;
            if (runner == null || !runner.IsRunning
                || !runner.TryGetPlayerObject(runner.LocalPlayer, out var playerObject)
                || !playerObject.TryGetComponent(out state))
            {
                if (reportError) ReportError("Local lobby player state is not available yet.");
                return false;
            }
            return true;
        }

        public bool TryStartMatch() => TryStartMatch(rematch: false);

        internal bool TryStartRetainedRematch()
        {
            var authority = MatchAuthorityRuntime.EnsureExists(_bootstrap);
            return !authority.IsCompletingMatch && !authority.RequiresFreshHostBinding
                && TryStartMatch(rematch: true);
        }

        private bool TryStartMatch(bool rematch)
        {
            if (_matchStartInProgress)
            {
                Debug.LogWarning("[LobbyManager] Start match ignored: a match start is already in progress.");
                return false;
            }

            if (_bootstrap == null || _bootstrap.State != NetworkSessionState.InLobby)
            {
                ReportError("Start rejected: session is not in the lobby.");
                return false;
            }

            var runner = _bootstrap.Runner;
            if (!CanStartInLobby(runner))
            {
                ReportError("Cannot start a match until the original Photon room is connected. Create a new room if reconnect failed.");
                return false;
            }

            var authority = MatchAuthorityRuntime.EnsureExists(_bootstrap);
            if (authority.IsCompletingMatch)
            {
                ReportError("PREVIOUS_RESULT_PENDING");
                return false;
            }

            var state = BuildStateFromRunner(rematch);
            if (!state.CanStartMatch)
            {
                ReportError("Start rejected: 1-4 players are required and every non-host player must be ready.");
                return false;
            }

            if (!rematch && TryGetLocalPlayerState(out var local, false) && EchoProtocol.UI.LobbySelectionMemory.IsRestoring(local))
                return false;

            if (!_bootstrap.TryBeginMatchStartGate())
            {
                ReportError("Start rejected: the room roster could not be frozen.");
                return false;
            }

            _matchStartInProgress = true;

            string loadingAttempt;
            try
            {
                loadingAttempt = MatchLoadingCoordinator.EnsureExists(_bootstrap).BeginHost(
                    runner, LobbyMapCatalog.SceneName(LobbyMapCatalog.RoomGameMode(runner), LobbyMapCatalog.Selected(runner)));
            }
            catch (Exception error)
            {
                _bootstrap.CancelMatchStartGate();
                _matchStartInProgress = false;
                ReportError($"Could not announce match loading: {error.Message}");
                return false;
            }

            RuntimeLog.Log(
                RuntimeLogCategory.Lobby,
                $"[LobbyManager] Host validated {state.CurrentPlayers} ready players. Confirming backend authority.");

            _ = StartMatchAsync(runner, loadingAttempt, rematch);
            return true;
        }

        internal static bool RequiresAutomaticBalance(bool developmentBuild, bool salvage, ScenarioResolutionMode mode) =>
            !salvage && (!developmentBuild || mode == ScenarioResolutionMode.Adaptive);

        private async Task StartMatchAsync(NetworkRunner runner, string loadingAttempt, bool rematch)
        {
            string selectedScene = LobbyMapCatalog.SceneName(LobbyMapCatalog.RoomGameMode(runner), LobbyMapCatalog.Selected(runner));
            var loading = MatchLoadingCoordinator.Instance;
            MatchAuthorityRuntime authority = null;
            bool backendAccepted = false, sceneRequested = false, backendAbortAttempted = false;
            try
            {
                // Every frozen peer must have displayed the overlay before backend/scene work starts.
                if (loading == null || !await loading.WaitForAnnouncementsAsync(runner, loadingAttempt))
                {
                    ReportError("Match loading was not acknowledged by every player. Retry from the lobby.");
                    return;
                }
                authority =
                    MatchAuthorityRuntime.EnsureExists(
                        _bootstrap);

                if (authority.IsCompletingMatch)
                {
                    ReportError(
                        "Previous match is still being finalized.");
                    return;
                }

                if (!await EnsureLobbyBindingAsync(runner, authority))
                {
                    ReportError(authority.LastHostPreparationError ?? "Cannot prepare backend authority for this lobby.");
                    return;
                }
                if (!loading.IsCurrent(runner, loadingAttempt)) return;

                float bindingDeadline = Time.realtimeSinceStartup + 8f;
                float nextReconcile = 0f;
                string rosterError = "Active roster is not committed.";
                while (!TryValidateCommittedRoster(runner, authority, rematch, out rosterError)
                       && loading.IsCurrent(runner, loadingAttempt)
                       && Time.realtimeSinceStartup < bindingDeadline)
                {
                    if (Time.realtimeSinceStartup >= nextReconcile)
                    {
                        await authority.ReconcileDepartedLobbyPlayersAsync();
                        nextReconcile = Time.realtimeSinceStartup + 1f;
                    }
                    await Task.Delay(100);
                }

                if (!loading.IsCurrent(runner, loadingAttempt)) return;
                if (!TryValidateCommittedRoster(runner, authority, rematch, out rosterError))
                {
                    ReportError($"Backend player binding timed out: {rosterError}");
                    return;
                }

                var settings = ScenarioConfigAuthorityRuntime.EnsureExists().RuntimeSettings;
                bool salvage = LobbyMapCatalog.RoomGameMode(runner) == LobbyMapCatalog.SalvageMode;
                if (salvage) authority.RequestScenarioResolutionMode(ScenarioResolutionMode.Fixed);
                // Adaptive QA must pin the same policy and data isolation as release matches.
                bool automaticMode = RequiresAutomaticBalance(Debug.isDebugBuild, salvage,
                    authority.RequestedScenarioResolutionModeForScene(selectedScene));
                if (automaticMode)
                {
                    var prepared = await authority.PrepareAutomaticBalanceAsync(selectedScene);
                    if (!loading.IsCurrent(runner, loadingAttempt)) return;
                    if (!prepared.Accepted || prepared.Adaptive && settings == null)
                    {
                        ReportError(prepared.Accepted ? "Thiếu thiết lập Adaptive của bản game." : prepared.Error);
                        return;
                    }
                    bool adaptive = prepared.Adaptive;
                    authority.RequestScenarioResolutionMode(adaptive ? ScenarioResolutionMode.Adaptive : ScenarioResolutionMode.Fixed);
                    settings?.ConfigureAutomaticAdaptive(adaptive);
                }
                var needsSnapshot =
                    authority.RequestedScenarioResolutionModeForScene(selectedScene) ==
                        ScenarioResolutionMode.Adaptive;
                if (needsSnapshot)
                {
                    if (settings == null)
                    {
                        ReportError("AED pre-match rejected: AEDRuntimeSettings is missing.");
                        return;
                    }
                    if (authority.MatchId == Guid.Empty)
                    {
                        ReportError("AED pre-match rejected: backend match ID is missing.");
                        return;
                    }
                    _preMatchCancellation = new CancellationTokenSource();
                    var matchId = authority.MatchId;
                    var decisionId = ScenarioConfigAuthorityRuntime.CreateDecisionId(
                        matchId, ScenarioDecisionPoint.PreMatch, "PRE_MATCH", 0);
                    var api = new AEDSnapshotApiService();
                    var (decision, resolveError) = await api.ResolvePreMatchAsync(matchId, decisionId,
                        authority.ExperimentCondition, _preMatchCancellation.Token);
                    if (decision == null || !Guid.TryParse(decision.decisionId, out decisionId) ||
                        !Guid.TryParse(decision.snapshotId, out var snapshotId)
                        || snapshotId == Guid.Empty || decision.matchId != matchId.ToString("D"))
                    {
                        ReportError("AED pre-match: " + (resolveError ?? "Backend returned an invalid match or snapshot ID."));
                        return;
                    }
                    Debug.Log(
                        $"[AED_P8][PREMATCH_BACKEND] " +
                        $"match={matchId:D} " +
                        $"result={decision.resolutionResult} " +
                        $"fixedFallback={decision.usedFixedFallback} " +
                        $"fallbackReason={decision.fallbackReasonCode} " +
                        $"candidate={decision.candidateValidationStatus}");

                    if (automaticMode && decision.usedFixedFallback)
                    {
                        authority.RequestScenarioResolutionMode(ScenarioResolutionMode.Fixed);
                        settings.ConfigureAutomaticAdaptive(false);
                        goto StartWithSelectedMode;
                    }

                    if (settings.ExtendedPolicyGameplayEnabled &&
                        decision.usedFixedFallback && !decision.IsManaged)
                    {
                        ReportError(
                            "AED gameplay rejected: Backend issued fixed fallback. " +
                            decision.fallbackReasonCode);
                        return;
                    }

                    _snapshotProvider = new BackendAdaptiveInputSnapshotProvider();
                    if (!await _snapshotProvider.PrepareAsync(matchId, decisionId,
                            _preMatchCancellation.Token))
                    {
                        ReportError(
                            "AED snapshot rejected: " + _snapshotProvider.LastReason);
                        return;
                    }
                    var request = new ScenarioResolutionRequest(decisionId, matchId,
                        ScenarioResolutionMode.Adaptive, ScenarioDecisionPoint.PreMatch,
                        "PRE_MATCH", authority.ExperimentCondition);
                    if (!_snapshotProvider.TryGetSnapshot(request, out var snapshot,
                            out var currency, out _)
                        || snapshot.SnapshotId != snapshotId
                        || snapshot.SnapshotContentFingerprint != decision.snapshotContentFingerprint
                        || snapshot.RosterIdentity != decision.rosterIdentity
                        || !currency.IsCurrent || _preMatchCancellation.IsCancellationRequested
                        || authority.MatchId != matchId || !loading.IsCurrent(runner, loadingAttempt)
                        || !_bootstrap.IsMatchStartPending
                        || !TryValidateCommittedRoster(runner, authority, rematch, out _))
                    {
                        ReportError("AED pre-match snapshot changed before match start.");
                        return;
                    }
                    if (settings.ExtendedPolicyGameplayEnabled
                        && authority.Difficulty != MatchDifficulty.Normal)
                    {
                        ReportError("AED v2 gameplay requires Normal difficulty.");
                        return;
                    }
                    settings.TryBuildPolicyConfig(out var policy, out _);
                    settings.TryBuildEvidencePolicy(out var evidence, out _);
                    var gate = AEDInputGate.Evaluate(snapshot, request, policy,
                        evidence, currency);
                    if (gate.Status == AEDInputGateStatus.Invalid && !(decision.IsManaged && decision.usedFixedFallback))
                    {
                        ReportError("AED pre-match input invalid: "
                            + string.Join(",", gate.Reasons));
                        return;
                    }
                    Debug.Log(
                        $"[AED_V2][BASELINE] match={matchId:D} " +
                        $"snapshot={snapshot.SnapshotId:D} " +
                        $"validity={snapshot.SnapshotValidity} " +
                        $"missing={snapshot.MissingProfileUserIds.Count} " +
                        $"plan={AEDv2Plan.Normal().Fingerprint()}");

                    if (decision.resolutionResult == "ADAPTIVE_CONFIG_ISSUED" || decision.IsManaged && decision.usedFixedFallback)
                    {
                        if (!ScenarioConfigAuthorityRuntime.EnsureExists()
                                .TryStageBackendPreMatch(matchId, decision))
                        {
                            ReportError(
                                "AED Backend candidate rejected by Unity validation.");
                            return;
                        }

                        Debug.Log(
                            $"[AED_P8][PREMATCH_STAGED] " +
                            $"match={matchId:D} " +
                            $"config={decision.config.scenarioConfigId} " +
                            $"version={decision.config.scenarioConfigVersion} " +
                            $"budget={decision.config.supportItemBudget}");
                    }
                    await authority.StageV02PreMatchAsync(selectedScene, _preMatchCancellation.Token);
                    if (decision.IsManaged && !decision.usedFixedFallback && !authority.HasStagedV02PreMatch &&
                        (settings.PacingV02GameplayEnabled || decision.preMatchRule == "AED-PRE-030-BOTH-HIGH-INCREASE"))
                    {
                        var fallbackId = AEDV02Plan.FixedFallbackDecisionId(decisionId);
                        var (fallback, fallbackError) = await api.ResolvePreMatchAsync(matchId, fallbackId,
                            authority.ExperimentCondition, _preMatchCancellation.Token, decisionId);
                        if (_preMatchCancellation.IsCancellationRequested || authority.MatchId != matchId || !loading.IsCurrent(runner, loadingAttempt) ||
                            fallback?.usedFixedFallback != true ||
                            !ScenarioConfigAuthorityRuntime.EnsureExists().TryStageBackendPreMatch(matchId, fallback))
                        {
                            ReportError("AED v0.2 không lấy được cấu hình Fixed dự phòng. " + fallbackError);
                            return;
                        }
                        _snapshotProvider.Dispose();
                        _snapshotProvider = null;
                        if (automaticMode)
                        {
                            ScenarioConfigAuthorityRuntime.Instance.ClearStagedBackendPreMatch(matchId);
                            authority.RequestScenarioResolutionMode(ScenarioResolutionMode.Fixed);
                            settings.ConfigureAutomaticAdaptive(false);
                        }
                        Debug.Log($"[AED_V02][PREMATCH_FIXED_FALLBACK] match={matchId:D} decision={fallback.decisionId} reason={fallback.fallbackReasonCode}");
                    }
                    else if (settings.PacingV02GameplayEnabled && decision.resolutionResult == "ADAPTIVE_CONFIG_ISSUED" &&
                        decision.config.chaseSpeed != FixedDirector.FixedBaselineChaseSpeed && !authority.HasStagedV02PreMatch)
                    {
                        ReportError("AED v0.2 chưa duyệt kế hoạch trước trận.");
                        return;
                    }
                }

                StartWithSelectedMode:
                if (!loading.IsCurrent(runner, loadingAttempt)) return;
                if (automaticMode)
                {
                    var session = runner.SessionInfo;
                    var key = MatchAuthorityRuntime.ScenarioResolutionModeSessionProperty;
                    var selectedMode = authority.RequestedScenarioResolutionModeForScene(selectedScene) == ScenarioResolutionMode.Adaptive
                        ? "ADAPTIVE" : "FIXED";
                    bool alreadyPublished = session.IsValid && session.Properties != null &&
                        session.Properties.TryGetValue(key, out var currentMode) &&
                        string.Equals((string)currentMode, selectedMode, StringComparison.Ordinal);
                    if (!alreadyPublished && (!session.IsValid ||
                        !session.UpdateCustomProperties(new Dictionary<string, SessionProperty> { [key] = selectedMode })))
                    {
                        Debug.LogWarning($"[LobbyManager] Session mode update rejected. Valid={session.IsValid}; Desired={selectedMode}");
                        ReportError("Không đồng bộ được chế độ trận. Vui lòng thử lại.");
                        return;
                    }
                }
                Debug.LogWarning(
                    $"[NETDIAG][BeforeBackendStart] " +
                    $"SameRunner={ReferenceEquals(runner, _bootstrap?.Runner)}; " +
                    $"Running={runner != null && runner.IsRunning}; " +
                    $"Server={runner != null && runner.IsServer}; " +
                    $"SceneAuthority={runner != null && runner.IsSceneAuthority}; " +
                    $"SessionValid={runner != null && runner.SessionInfo.IsValid}; " +
                    $"BootstrapState={_bootstrap?.State}");
                // SessionInfo.IsValid is transiently false while Photon acknowledges
                // any pending IsOpen/IsVisible/custom-property update.
                var sessionReadyDeadline = Time.realtimeSinceStartup + 10f;
                while (ReferenceEquals(runner, _bootstrap?.Runner)
                       && runner != null
                       && runner.IsRunning
                       && runner.IsServer
                       && _bootstrap.State == NetworkSessionState.InLobby
                       && !runner.SessionInfo.IsValid
                       && Time.realtimeSinceStartup < sessionReadyDeadline)
                {
                    await Task.Delay(100);
                }

                if (!loading.IsCurrent(runner, loadingAttempt)) return;
                if (!CloudRejoinGuard.CanStartNewMatch(runner)
                    || !ReferenceEquals(runner, _bootstrap?.Runner)
                    || !runner.IsRunning
                    || !runner.IsServer
                    || !runner.IsSceneAuthority
                    || _bootstrap.State != NetworkSessionState.InLobby
                    || !runner.SessionInfo.IsValid)
                {
                    ReportError("Fusion room information is not ready. Match was not started; retry after room synchronization.");
                    return;
                }
                bool useRemoteFixed =
                    authority.RequestedScenarioResolutionModeForScene(selectedScene) == ScenarioResolutionMode.Fixed
                    && (selectedScene == GameSceneName
                        || selectedScene == LobbyMapCatalog.ExplorationScene
                        || (_useRemoteFixedBalanceTest && selectedScene == AlienHuntMission.SceneName));

                var (accepted, error) =
                    await authority.StartMatchAsync(useRemoteFixed);
                Debug.LogWarning(
                    $"[NETDIAG][BackendStartResult] Accepted={accepted}; " +
                    $"SameRunner={ReferenceEquals(runner, _bootstrap?.Runner)}; " +
                    $"Running={runner != null && runner.IsRunning}; " +
                    $"Server={runner != null && runner.IsServer}; " +
                    $"SceneAuthority={runner != null && runner.IsSceneAuthority}; " +
                    $"SessionValid={runner != null && runner.SessionInfo.IsValid}; " +
                    $"BootstrapState={_bootstrap?.State}");
                if (!accepted)
                {
                    if (error?.StartsWith("MATCH_LEASE_EXPIRED:", StringComparison.Ordinal) == true)
                        authority.RequireFreshLobbyBinding();
                    ReportError($"Backend rejected match start: {error}");
                    return;
                }
                backendAccepted = true;
                if (!salvage && loading.IsCurrent(runner, loadingAttempt))
                    await RevalidateTeamToolsAsync(runner, authority, loading, loadingAttempt);
                if (!loading.IsCurrent(runner, loadingAttempt)) return;
                if (!CloudRejoinGuard.CanStartNewMatch(runner))
                {
                    ReportError("Photon room lost matchmaking during match start.");
                    return;
                }
                loading.BackendAuthorized(
                    runner,
                    loadingAttempt,
                    authority.TryGetRemoteFixedBalance(out _));

                if (runner == null || runner != _bootstrap?.Runner || !runner.IsRunning
                    || !runner.IsServer || !runner.IsSceneAuthority
                    || _bootstrap.State != NetworkSessionState.InLobby)
                {
                    ReportError("Match start aborted: authoritative runner is no longer available.");
                    if (_bootstrap != null) await _bootstrap.ShutdownRunnerAsync();
                    return;
                }

                var cloudReadyDeadline = Time.realtimeSinceStartup + 10f;
                while (ReferenceEquals(runner, _bootstrap?.Runner)
                       && runner != null
                       && runner.IsRunning
                       && runner.IsServer
                       && _bootstrap.State == NetworkSessionState.InLobby
                       && !runner.SessionInfo.IsValid
                       && Time.realtimeSinceStartup < cloudReadyDeadline)
                {
                    await Task.Delay(100);
                }
                if (!loading.IsCurrent(runner, loadingAttempt)) return;
                if (!CloudRejoinGuard.CanStartNewMatch(runner) || !_bootstrap.CloseRoomForMatchStart())
                {
                    ReportError("Fusion room was not ready after backend start; aborting backend match without shutting down the Lobby.");
                    if (ReferenceEquals(runner, _bootstrap?.Runner))
                    {
                        backendAbortAttempted = true;
                        bool backendAborted = await authority.EndAsync("FUSION_ROOM_NOT_READY");
                        if (!backendAborted)
                            Debug.LogWarning("[LobbyManager] Backend match abort was not confirmed; check backend state before retry.");
                    }
                    return;
                }

                RuntimeLog.Log(
                RuntimeLogCategory.Lobby,
                $"[LobbyManager] Backend confirmed match. Loading '{selectedScene}'.");
                loading.BeginSceneTransition(runner, loadingAttempt);
                sceneRequested = true;
                await runner.LoadScene(
                    selectedScene,
                    UnityEngine.SceneManagement.LoadSceneMode.Single);
            }
            catch (Exception exception)
            {
                ReportError($"Match scene load failed: {exception.Message}");
                Debug.LogException(exception);
                // A failed scene has no gameplay snapshot for a graceful Host handoff.
                // The cinematic recovery action uses the guarded failed-loading abort path.
                if (_bootstrap != null && (loading == null || !loading.Snapshot.IsVisible))
                    await _bootstrap.ShutdownRunnerAsync();
            }
            finally
            {
                // A timeout/disconnect while awaiting backend approval must not start a hidden match later.
                if (backendAccepted && !sceneRequested && !backendAbortAttempted && authority != null
                    && runner != null && runner == _bootstrap?.Runner && runner.IsRunning && runner.IsServer)
                {
                    try { await authority.EndAsync("MATCH_LOADING_CANCELLED"); }
                    catch (Exception error) { Debug.LogWarning($"[LobbyManager] Loading cancellation cleanup: {error.Message}"); }
                }

                if (_bootstrap == null ||
                    _bootstrap.State != NetworkSessionState.InMatch)
                {
                    ClearPreparedSnapshot();

                    ScenarioConfigAuthorityRuntime.Instance
                        ?.ClearStagedBackendPreMatch(Guid.Empty);
                    MatchAuthorityRuntime.Instance?.ClearStagedV02PreMatch();
                }
                _preMatchCancellation?.Dispose();
                _preMatchCancellation = null;
                _bootstrap?.CancelMatchStartGate();
                _matchStartInProgress = false;
            }
        }

        private static async Task RevalidateTeamToolsAsync(NetworkRunner runner, MatchAuthorityRuntime authority,
            MatchLoadingCoordinator loading, string attempt)
        {
            var checks = new List<(LobbyPlayerState State, int ToolId, Task<PlayerEntitlementStatus> Result)>();
            foreach (var player in runner.ActivePlayers)
            {
                if (!runner.TryGetPlayerObject(player, out var playerObject) ||
                    !playerObject.TryGetComponent<LobbyPlayerState>(out var state) || state.ToolId == 0 ||
                    !LobbySelectionEntitlements.TryGetRequiredItems(LobbySelectionKind.Tool, 0, state.ToolId, out var items))
                    continue;
                checks.Add((state, state.ToolId, authority.CheckPlayerEntitlementsAsync(state, items)));
            }
            if (checks.Count == 0) return;

            var pending = checks.ConvertAll(check => check.Result);
            // Tool verification is best-effort at match start. Only completed server denials can change the roster.
            await Task.WhenAny(Task.WhenAll(pending), Task.Delay(TimeSpan.FromSeconds(3)));
            if (!loading.IsCurrent(runner, attempt)) return;

            foreach (var (state, toolId, result) in checks)
            {
                if (result.IsCompletedSuccessfully && result.Result == PlayerEntitlementStatus.NotOwned &&
                    state != null && state.Object != null && state.Object.IsValid &&
                    state.Object.HasStateAuthority && state.ToolId == toolId)
                    state.SetGameplayToolId(0);
            }
        }

        private Task<bool> EnsureLobbyBindingAsync(NetworkRunner runner, MatchAuthorityRuntime authority)
        {
            if (_lobbyBindingTask is { IsCompleted: false }) return _lobbyBindingTask;
            if (!authority.RequiresFreshHostBinding) return Task.FromResult(true);
            _lobbyBindingTask = PrepareLobbyBindingAsync(runner, authority);
            return _lobbyBindingTask;
        }

        private async Task<bool> PrepareLobbyBindingAsync(NetworkRunner runner, MatchAuthorityRuntime authority)
        {
            try
            {
                if (runner == null || !runner.IsRunning || !runner.IsServer
                    || !runner.IsSceneAuthority || !runner.SessionInfo.IsValid) return false;
                if (!authority.HasBinding || authority.RoomPublicationConfirmed)
                    if (!await authority.PrepareNextMatchAsync(
                            runner.SessionInfo.Name, runner.SessionInfo.MaxPlayers)) return false;

                if (this == null || runner != _bootstrap?.Runner || !runner.IsRunning
                    || !runner.IsServer || _bootstrap.State != NetworkSessionState.InLobby
                    || !runner.SessionInfo.IsValid) return false;
                _bootstrap.UpdateRoomProperties(authority.BuildBindingSessionProperties());
                var deadline = Time.realtimeSinceStartup + 10f;
                while (runner == _bootstrap?.Runner && runner.IsRunning
                    && Time.realtimeSinceStartup < deadline)
                {
                    if (runner.SessionInfo.Properties != null
                        && runner.SessionInfo.Properties.TryGetValue(
                            MatchAuthorityRuntime.MatchIdSessionProperty, out var published)
                        && Guid.TryParse((string)published, out var publishedId)
                        && publishedId == authority.MatchId)
                        break;
                    await Task.Delay(100);
                }
                if (!await authority.ConfirmHostRoomReadyAsync(runner)) return false;
                if (this == null || runner != _bootstrap?.Runner || !runner.IsRunning
                    || !runner.IsServer || _bootstrap.State != NetworkSessionState.InLobby
                    || !runner.SessionInfo.IsValid) return false;
                runner.SessionInfo.IsOpen = true;
                runner.SessionInfo.IsVisible = true;

                if (TryGetLocalPlayerState(out var localPlayerState, false))
                    authority.TrySubmitLocalIdentity(localPlayerState, force: true);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[LobbyManager] Backend lobby binding failed: {exception.Message}");
                return false;
            }
        }

        private static bool TryValidateCommittedRoster(
            NetworkRunner runner,
            MatchAuthorityRuntime authority,
            bool rematch,
            out string error)
        {
            error = string.Empty;

            if (runner == null
                || !runner.IsRunning
                || !runner.IsServer
                || authority == null
                || !authority.IsHostBinding)
            {
                error = "authoritative session is unavailable";
                return false;
            }

            var playerObjects =
                new HashSet<NetworkId>();

            var backendUsers =
                new HashSet<Guid>();

            var count = 0;

            foreach (var player in
                     runner.ActivePlayers)
            {
                count++;

                if (!runner.TryGetPlayerObject(
                        player,
                        out var playerObject)
                    || playerObject == null
                    || !playerObject.IsValid
                    || playerObject.InputAuthority != player
                    || !playerObjects.Add(playerObject.Id)
                    || !playerObject.TryGetComponent<LobbyPlayerState>(
                        out var lobbyState)
                    || lobbyState.Disconnected
                    || !lobbyState.HasVerifiedBackendIdentity
                    || !Guid.TryParse(
                        lobbyState.BackendUserId.ToString(),
                        out var backendUserId)
                    || !backendUsers.Add(backendUserId))
                {
                    error =
                        $"player {player} has no unique committed PlayerObject/backend identity";
                    return false;
                }

                var actorNumber =
                    runner.GetPlayerActorId(player)
                    ?? (runner.LocalPlayer == player
                        ? player.PlayerId
                        : 0);

                if (actorNumber < 1
                    || lobbyState.FusionActorNumber != actorNumber
                    || !authority.IsPlayerBound(
                        actorNumber,
                        backendUserId.ToString("D")))
                {
                    error =
                        $"player {player} actor/backend binding is not current";
                    return false;
                }

                if (!rematch && player != runner.LocalPlayer
                    && !lobbyState.IsReady)
                {
                    error =
                        $"non-host player {player} is not ready";
                    return false;
                }
            }

            if (count is < 1 or > 4)
            {
                error =
                    $"active roster size {count} is outside the supported 1-4 range";
                return false;
            }

            if (authority.BoundPlayerCount != count)
            {
                error =
                    $"backend roster count {authority.BoundPlayerCount} does not match active Fusion roster {count}";
                return false;
            }

            return true;
        }

        /// <summary>Rebuilds the display snapshot exclusively from Fusion ActivePlayers.</summary>
        public void RefreshFromRunner()
        {
            CurrentState = BuildStateFromRunner();
            OnRoomUpdated?.Invoke(CurrentState);
        }

        private bool CanStartInLobby(NetworkRunner runner) =>
            _bootstrap?.State == NetworkSessionState.InLobby
            && !_bootstrap.IsMatchStartPending
            && CloudRejoinGuard.CanStartNewMatch(runner)
            && runner.IsServer && runner.IsSceneAuthority
            && runner.SessionInfo.IsValid && !runner.IsSceneManagerBusy;

        private RoomInfoViewModel BuildStateFromRunner(bool rematch = false)
        {
            var runner = _bootstrap?.Runner;
            if (runner == null || !runner.IsRunning)
            {
                return new RoomInfoViewModel();
            }

            var members = new List<LobbyMemberViewModel>();
            var localReady = false;
            foreach (var player in runner.ActivePlayers)
            {
                var isReady = false;
                var teamId = 0;
                var characterId = 0;
                var characterOutfitId = 0;
                var petId = 0;
                var petSkinId = 0;
                var toolId = 0;
                var operatorName = string.Empty;
                if (runner.TryGetPlayerObject(player, out var playerObject)
                    && playerObject.TryGetComponent<LobbyPlayerState>(out var playerState))
                {
                    isReady = playerState.IsReady;
                    teamId = playerState.TeamId;
                    characterId = playerState.CharacterId;
                    characterOutfitId = playerState.CharacterOutfitId;
                    petId = playerState.PetId;
                    petSkinId = playerState.PetSkinId;
                    toolId = playerState.ToolId;
                    operatorName = playerState.OperatorName.ToString();
                }

                var isLocal = player == runner.LocalPlayer;
                if (isLocal) localReady = isReady;
                members.Add(new LobbyMemberViewModel
                {
                    PlayerRef = player,
                    ActorId = runner.GetPlayerActorId(player) ?? player.PlayerId,
                    IsLocal = isLocal,
                    IsReady = isReady,
                    TeamId = teamId,
                    CharacterId = characterId,
                    CharacterOutfitId = characterOutfitId,
                    PetId = petId,
                    PetSkinId = petSkinId,
                    ToolId = toolId,
                    OperatorName = operatorName,
                });
            }
            members.Sort((left, right) => left.ActorId.CompareTo(right.ActorId));

            var session = runner.SessionInfo;
            var supportedRoster =
                members.Count is >= 1 and <= 4;

            var requiredPlayersReady =
                members.TrueForAll(
                    member => member.PlayerRef == runner.LocalPlayer
                              || member.IsReady);

            return new RoomInfoViewModel
            {
                RoomName = session.IsValid ? session.Name : _bootstrap.CurrentSessionName,
                MaxPlayers = session.IsValid ? session.MaxPlayers : 0,
                CurrentPlayers = members.Count,
                IsHost = runner.IsServer,
                IsReady = localReady,
                CanStartMatch = CanStartInLobby(runner)
                                && supportedRoster
                                && (rematch || requiredPlayersReady),
                Members = members,
            };
        }

        private void HandlePlayerChanged(PlayerRef player)
        {
            _preMatchCancellation?.Cancel();
            RefreshFromRunner();
        }

        private void ClearPreparedSnapshot()
        {
            _preMatchCancellation?.Cancel();
            _snapshotProvider?.Dispose();
            _snapshotProvider = null;
        }

        private void HandleSelectionResult(LobbySelectionResult result)
        {
            OnSelectionRequestCompleted?.Invoke(result);
            RefreshFromRunner();
        }

        private void HandleSessionStateChanged(NetworkSessionState state, string message)
        {
            if (state == NetworkSessionState.InLobby && UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == NetworkBootstrap.LobbySceneName)
                _matchStartInProgress = false;
            if (state == NetworkSessionState.Disconnected || state == NetworkSessionState.Failed)
            {
                // A disconnected session always rebuilds to an empty, not-ready state.
            }
            RefreshFromRunner();
        }

        private bool ValidateRoomName(string roomName)
        {
            if (!string.IsNullOrWhiteSpace(roomName)) return true;
            ReportError("Room name is required.");
            return false;
        }

        private void ReportError(string message)
        {
            if (_matchStartInProgress) MatchLoadingCoordinator.Instance?.AbortHost(_bootstrap?.Runner, message);
            Debug.LogWarning($"[LobbyManager] {message}");
            OnLobbyError?.Invoke(message);
        }
    }
}
