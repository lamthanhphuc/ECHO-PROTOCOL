using System;
using System.Collections.Generic;
using EchoProtocol.AI.Listener.Noise;
using EchoProtocol.Diagnostics;
using EchoProtocol.Settings;
using EchoProtocol.Tools.Scanner;
using EchoProtocol.TeamTools;
using Fusion;
using UnityEngine;
using UnityEngine.InputSystem;
using EchoProtocol.Networking.Authority;

namespace EchoProtocol.Networking
{
    /// <summary>Owned-player command gateway. All interaction RPCs pass through this behaviour.</summary>
    public sealed class NetworkPlayerInteractor : NetworkBehaviour, IInputAuthorityGained
    {
        private const float DoorJammerInteractionDistance = 4f;

        public static event Action<InteractionRequestResult> LocalRequestCompleted;

        [SerializeField] private InputActionAsset _inputActions;
        [SerializeField] private Transform _rayOrigin;
        [SerializeField, Min(0.1f)] private float _localDetectionDistance = 3f;
        [Networked] public int FirstAidRevivesUsedThisMatch { get; private set; }
        private NetworkPlayerLifeState _currentReviveTarget;
        public NetworkPlayerLifeState CurrentReviveTarget => _currentReviveTarget;
        public GameObject NoiseMakerPreviewPrefab => _noiseMakerBeaconPrefab;
        public GameObject DoorJammerPreviewPrefab =>
            Resources.Load<GameObject>(
                "Network/PF_DoorJammer");
        public bool IsTeamToolPickupBlocked { get; private set; }

        [SerializeField] private LayerMask _interactionLayers = ~0;
        [SerializeField] private TeamToolPickupCatalog _teamToolPickupCatalog;
        [SerializeField] private GameObject _noiseMakerBeaconPrefab; // Gán DistressBeaconDeployed prefab trong Inspector

        private static readonly Vector3
            DoorJammerPlacementCheckHalfExtents =
                new Vector3(
                    0.22f,
                    1.55f,
                    1.65f);
        [SerializeField] private AudioClip _coreStabilizerPulseClip;

        [Networked] private uint LastProcessedSequence { get; set; }
        [Networked] private TickTimer TeamToolCooldown { get; set; }
        [Networked] private TickTimer HelpPingCooldown { get; set; }
        [Networked] private uint TeamToolOrdinal { get; set; }
        [Networked] private uint HelpPingOrdinal { get; set; }
        [Networked] private TickTimer CoreStabilizerActiveTimer { get; set; }

        private readonly List<LobbyPlayerState> _stabilizerBuffedPlayers = new List<LobbyPlayerState>();
        private Animator _coreStabilizerAnimator;
        private bool _coreStabilizerVisualActive;
        private float _offlineCoreStabilizerCooldownUntil;

        private InputAction _interactAction;
        private InputAction _dropCoreAction;
        private InputAction _teamToolAction;
        private InputAction _placementPreviewAction;
        private InputAction _helpPingAction;
        private uint _nextSequence;
        private NetworkId _lastRequestedTargetId;
        private float _lastInteractionRequestTime;
        private bool _suppressInteractionPrompt;

        public NetworkInteractable CurrentCandidate { get; private set; }
        public bool IsInteractionPromptSuppressed => _suppressInteractionPrompt;
        public bool IsDoorJammerPreviewActive { get; private set; }
        public bool IsNoiseMakerPreviewActive { get; private set; }

        public void SetInteractionPromptSuppressed(bool suppressed)
        {
            if (_suppressInteractionPrompt == suppressed)
            {
                return;
            }

            _suppressInteractionPrompt = suppressed;
            if (suppressed)
            {
                if (_currentReviveTarget != null) RequestCancelRevive(_currentReviveTarget);
                CurrentCandidate = null;
                IsTeamToolPickupBlocked = false;
                _currentReviveTarget = null;
                IsDoorJammerPreviewActive = false;
                IsNoiseMakerPreviewActive = false;
            }
        }

        private void Awake()
        {
            _interactAction = _inputActions?.FindActionMap("Player", false)?.FindAction("Interact", false);
            GameplayInputSettings.RegisterAction(_interactAction);
            _dropCoreAction = new InputAction("DropCore", InputActionType.Button, "<Keyboard>/g");
            _teamToolAction = new InputAction("UseTeamTool", InputActionType.Button);
            _teamToolAction.AddBinding("<Mouse>/leftButton");
            _placementPreviewAction = new InputAction(
                "ToggleTeamToolPlacementPreview",
                InputActionType.Button,
                "<Mouse>/rightButton");
            _helpPingAction = new InputAction("HelpPing", InputActionType.Button, "<Keyboard>/h");
        }

        private void Start()
        {
            if (Object == null || !Object.IsValid)
            {
                _interactAction?.Enable();
                _dropCoreAction?.Enable();
                _teamToolAction?.Enable();
                _placementPreviewAction?.Enable();
                _helpPingAction?.Enable();
            }
        }

        public override void Spawned()
        {
            if (Object.HasStateAuthority && !global::EchoProtocol.Networking.NetworkBootstrap.IsHostMigrationResumeActive)
            {
                FirstAidRevivesUsedThisMatch = 0;
            }

            if (!Object.HasInputAuthority) return;
            _interactAction?.Enable();
            _dropCoreAction?.Enable();
            _teamToolAction?.Enable();
            _placementPreviewAction?.Enable();
            _helpPingAction?.Enable();
        }

        // Fusion does not invoke Spawned again when a restored player gains InputAuthority.
        public void InputAuthorityGained()
        {
            if (Object == null || !Object.HasInputAuthority) return;
            _interactAction?.Enable();
            _dropCoreAction?.Enable();
            _teamToolAction?.Enable();
            _placementPreviewAction?.Enable();
            _helpPingAction?.Enable();
            RuntimeLog.Log(RuntimeLogCategory.Interaction,
                $"NPI_INPUT_REBIND|cause=authority-gained|object={Object.Id}|gEnabled={_dropCoreAction?.enabled}");
        }

        public void ResetForMatchAuthoritative()
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority)
            {
                return;
            }

            FirstAidRevivesUsedThisMatch = 0;
            GetComponent<EchoProtocol.Tools.Scanner.NetworkFieldScanner>()?.ResetForMatchAuthoritative();

            ResetTeamToolRuntimeAuthoritative();
        }

        public override void Despawned(NetworkRunner runner, bool hasState)
        {
            CurrentCandidate = null;
            IsTeamToolPickupBlocked = false;
            IsDoorJammerPreviewActive = false;
            IsNoiseMakerPreviewActive = false;
            _interactAction?.Disable();
            _dropCoreAction?.Disable();
            _teamToolAction?.Disable();
            _placementPreviewAction?.Disable();
            _helpPingAction?.Disable();
            ClearStabilizerBuffedPlayers();
        }

        private void OnDisable() => _toolInputArmed = false;

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) _toolInputArmed = false;
        }

        private void OnDestroy()
        {
            GameplayInputSettings.UnregisterAction(_interactAction);
            _dropCoreAction?.Dispose();
            _teamToolAction?.Dispose();
            _placementPreviewAction?.Dispose();
            _helpPingAction?.Dispose();
            ClearStabilizerBuffedPlayers();
        }

        public override void FixedUpdateNetwork()
        {
            if (Object != null && Object.HasStateAuthority)
            {
                UpdateCoreStabilizerAuthoritative();
            }
        }

        public override void Render()
        {
            var state = GetComponent<LobbyPlayerState>();
            bool active = state != null
                && state.ToolId == LobbyPlayerState.CoreStabilizerToolId
                && !CoreStabilizerActiveTimer.ExpiredOrNotRunning(Runner);
            Animator animator = FindCoreStabilizerAnimator();
            if (animator == null) return;

            bool changed = animator != _coreStabilizerAnimator || active != _coreStabilizerVisualActive;
            if (changed)
            {
                _coreStabilizerAnimator = animator;
                _coreStabilizerVisualActive = active;
                animator.SetBool("IsActive", active);
            }
            Transform field = animator.transform.Find("SupportFieldVFX");
            if (field != null)
            {
                field.gameObject.SetActive(active);
                if (active)
                {
                    field.position = transform.position + Vector3.up * 0.08f;
                    field.rotation = Quaternion.identity;
                    Vector3 parentScale = field.parent.lossyScale;
                    field.localScale = new Vector3(
                        1f / Mathf.Abs(parentScale.x),
                        1f / Mathf.Abs(parentScale.y),
                        1f / Mathf.Abs(parentScale.z));
                }
            }
            if (!changed) return;
            Transform origin = animator.transform.Find("Visual/DeviceVFXOrigin");
            if (origin == null) return;
            foreach (ParticleSystem particles in origin.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (active) particles.Play(true);
                else particles.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            }
        }

        private Animator FindCoreStabilizerAnimator()
        {
            foreach (Animator candidate in GetComponentsInChildren<Animator>(true))
            {
                if (candidate.transform.Find("SupportFieldVFX") != null) return candidate;
            }
            return null;
        }

        private bool _toolInputArmed;
        private string _toolInputScene;

        private void Update()
        {
            // Diagnostic only: one line per local G press, including early-return conditions.
            if (Runner != null && Runner.IsRunning
                && Object != null && Object.HasInputAuthority
                && Keyboard.current != null && Keyboard.current.gKey.wasPressedThisFrame)
            {
                var debugState = GetComponent<LobbyPlayerState>();
                RuntimeLog.Log(
                    RuntimeLogCategory.Interaction,
                    $"TT_DROP_KEY|player={Runner.LocalPlayer}|object={Object.Id}|tool={debugState?.ToolId}|core={debugState?.CarriedCoreId}|gameplay={debugState?.IsGameplayPlayer}|gActionEnabled={_dropCoreAction?.enabled}|suppressed={_suppressInteractionPrompt}|locked={PlayerInteractionControlLock.IsGameplayInputBlocked(gameObject)}|voicePanel={EchoProtocol.Voice.VoiceSettingsPanel.IsOpen}|localSequence={_nextSequence}|serverSequence={LastProcessedSequence}");
            }

            // A migration/rejoin can keep this PlayerObject but restore its InputAuthority
            // without rerunning Spawned. Repair locally disabled actions without touching
            // authoritative gameplay state or creating any NetworkObjects.
            if (Runner != null && Runner.IsRunning && Object != null
                && Object.HasInputAuthority
                && _dropCoreAction != null && !_dropCoreAction.enabled)
            {
                _interactAction?.Enable();
                _dropCoreAction.Enable();
                _teamToolAction?.Enable();
                _placementPreviewAction?.Enable();
                _helpPingAction?.Enable();
                RuntimeLog.Log(RuntimeLogCategory.Interaction,
                    $"NPI_INPUT_REBIND|cause=local-update|object={Object.Id}|gEnabled={_dropCoreAction.enabled}");
            }

            string scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            if (_toolInputScene != scene) { _toolInputScene = scene; _toolInputArmed = false; }
            if (scene == "Lobby") { _toolInputArmed = false; return; }
            if (_suppressInteractionPrompt || PlayerInteractionControlLock.IsGameplayInputBlocked(gameObject))
            {
                _toolInputArmed = false;
                if (_currentReviveTarget != null) RequestCancelRevive(_currentReviveTarget);
                CurrentCandidate = null;
                IsTeamToolPickupBlocked = false;
                _currentReviveTarget = null;
                IsDoorJammerPreviewActive = false;
                IsNoiseMakerPreviewActive = false;
                return;
            }

            if (EchoProtocol.Voice.VoiceSettingsPanel.IsOpen)
            {
                _toolInputArmed = false;
                if (_currentReviveTarget != null) RequestCancelRevive(_currentReviveTarget);
                CurrentCandidate = null;
                IsTeamToolPickupBlocked = false;
                IsDoorJammerPreviewActive = false;
                IsNoiseMakerPreviewActive = false;
                return;
            }
            bool isOnline = Runner != null && Runner.IsRunning && Object != null && Object.IsValid;
            var playerState = GetComponent<LobbyPlayerState>();
            if (isOnline && (!Object.HasInputAuthority || (playerState != null && playerState.Object != null && playerState.Object.IsValid && !playerState.IsGameplayPlayer)))
            {
                _toolInputArmed = false;
                CurrentCandidate = null;
                IsTeamToolPickupBlocked = false;
                IsDoorJammerPreviewActive = false;
                IsNoiseMakerPreviewActive = false;
                return;
            }

            var mouse = Mouse.current;
            if (!_toolInputArmed && mouse != null && !mouse.leftButton.isPressed
                && !mouse.rightButton.isPressed && !mouse.leftButton.wasPressedThisFrame
                && !mouse.rightButton.wasPressedThisFrame) _toolInputArmed = true;

            if (_helpPingAction?.WasPerformedThisFrame() == true) RequestHelpPing();
            if ((_interactAction?.WasReleasedThisFrame() == true
                    || _teamToolAction?.WasReleasedThisFrame() == true)
                && _currentReviveTarget != null)
            {
                RequestCancelRevive(_currentReviveTarget);
            }

            var lifeState = GetComponent<NetworkPlayerLifeState>();
            if (NetworkPlayerFlashlight.IsResonating(gameObject) || lifeState != null && !lifeState.CanInitiateAction)
            {
                CurrentCandidate = null;
                IsTeamToolPickupBlocked = false;
                IsDoorJammerPreviewActive = false;
                IsNoiseMakerPreviewActive = false;
                return;
            }

            IsTeamToolPickupBlocked = false;
            CurrentCandidate = TryDetectCandidate(out var candidate) ? candidate : null;
            IsTeamToolPickupBlocked =
                CurrentCandidate != null
                && IsTeamToolPickup(CurrentCandidate)
                && playerState != null
                && (playerState.ToolId > 0 || AlienHuntMission.IsCarrying(gameObject));

            var inventory = GetComponent<PlayerInventory>();
            int equippedToolId =
                playerState != null && playerState.ToolId > 0
                    ? playerState.ToolId
                    : inventory != null
                        ? PlayerInventory.ResolveToolId(
                            inventory.TeamToolSlot)
                        : 0;

            bool toolSelected = EchoProtocol.Salvage.SalvageRunState.IsEquipmentSelected(gameObject);
            bool hasDoorJammer = toolSelected && equippedToolId == LobbyPlayerState.DoorJammerToolId;

            bool hasNoiseMaker = toolSelected && equippedToolId == LobbyPlayerState.NoiseMakerToolId;

            if (!hasDoorJammer)
            {
                IsDoorJammerPreviewActive = false;
            }

            if (!hasNoiseMaker)
            {
                IsNoiseMakerPreviewActive = false;
            }

            if (_toolInputArmed && _placementPreviewAction
                    ?.WasPerformedThisFrame() == true)
            {
                if (hasDoorJammer)
                {
                    IsDoorJammerPreviewActive =
                        !IsDoorJammerPreviewActive;

                    IsNoiseMakerPreviewActive = false;
                }
                else if (hasNoiseMaker)
                {
                    IsNoiseMakerPreviewActive =
                        !IsNoiseMakerPreviewActive;

                    IsDoorJammerPreviewActive = false;
                }
            }
            if (_currentReviveTarget == null || !_currentReviveTarget.IsReviveInProgress)
            {
                _currentReviveTarget = TryDetectReviveCandidate(out var reviveCandidate)
                    ? reviveCandidate
                    : null;
            }

            // One dispatch per G press, even when Fusion restores a disabled InputAction.
            // The keyboard path is also used by PlayerInventoryDropInput, but its local
            // inventory drop is explicitly rejected in active Fusion sessions; only this
            // NetworkPlayerInteractor sends the authoritative drop RPC.
            bool dropActionPressed = _dropCoreAction?.WasPerformedThisFrame() == true;
            bool dropKeyboardPressed = isOnline && Object.HasInputAuthority
                && Keyboard.current != null && Keyboard.current.gKey.wasPressedThisFrame;
            if (dropActionPressed || dropKeyboardPressed)
            {
                bool submitted = RequestDropCarriedItem();
                RuntimeLog.Log(RuntimeLogCategory.Interaction,
                    $"TT_DROP_DISPATCH|object={Object.Id}|source={(dropActionPressed ? "action" : "keyboard")}|submitted={submitted}|localSequence={_nextSequence}|serverSequence={LastProcessedSequence}");
            }

            bool useTeamToolPressed =
                _toolInputArmed && _teamToolAction?.WasPerformedThisFrame() == true;
            bool interactPressed =
                _interactAction?.WasPressedThisFrame() == true;

            bool placementPreviewActive =
                (hasDoorJammer
                    && IsDoorJammerPreviewActive)
                || (hasNoiseMaker
                    && IsNoiseMakerPreviewActive);

            if (placementPreviewActive
                && (useTeamToolPressed || interactPressed))
            {
                if (RequestUseTeamTool())
                {
                    IsDoorJammerPreviewActive = false;
                    IsNoiseMakerPreviewActive = false;
                }

                return;
            }

            if (useTeamToolPressed
                && !hasDoorJammer
                && !hasNoiseMaker)
            {
                RequestUseTeamTool();
            }

            if (!interactPressed) return;

            if (CurrentCandidate != null)
            {
                if (IsTeamToolPickupBlocked)
                {
                    return;
                }

                RequestInteraction(CurrentCandidate);
                return;
            }

            if (TryDetectHidingSpot(out var hidingSpot)
                && hidingSpot.CanInteract(gameObject))
            {
                hidingSpot.Interact(gameObject);
                return;
            }

            if (TryDetectReviveCandidate(out var targetLifeState))
            {
                // Only FAK-equipped players can revive teammates.
                var ps = GetComponent<LobbyPlayerState>();
                if (ps != null && ps.ToolId == 3)
                    RequestRevive(targetLifeState);
            }
        }

        private static bool IsTeamToolPickup(NetworkInteractable candidate)
        {
            return candidate is NetworkTeamToolPickup
                || candidate is NetworkToolPickup;
        }

        public bool RequestRevive(NetworkPlayerLifeState target)
        {
            if (Object == null || !Object.HasInputAuthority || target == null || target.Object == null)
            {
                return false;
            }

            RpcRequestRevive(target.Object.Id, NextSequence());
            _currentReviveTarget = target;
            return true;
        }

        public bool RequestCancelRevive(NetworkPlayerLifeState target)
        {
            if (Object == null || !Object.HasInputAuthority || target == null || target.Object == null)
            {
                return false;
            }

            RpcRequestCancelRevive(target.Object.Id, NextSequence());
            _currentReviveTarget = null;
            return true;
        }

        public bool RequestDropCarriedCore()
        {
            if (Object == null || !Object.HasInputAuthority) return false;
            RpcRequestDropCarriedCore(NextSequence());
            return true;
        }

        public bool RequestDropCarriedItem()
        {
            if (Object == null || !Object.IsValid || !Object.HasInputAuthority) return false;
            var salvage = EchoProtocol.Salvage.SalvageRunState.Instance;
            if (EchoProtocol.Salvage.SalvageSite.IsActive)
            {
                if (EchoProtocol.Salvage.SalvageRunState.IsScannerOpenFor(GetComponent<LobbyPlayerState>())) return true;
                if (salvage == null || salvage.Object == null || !salvage.Object.IsValid) return false;
                int seat = salvage.Seat(Runner.LocalPlayer);
                if (seat >= 0 && (salvage.PhysicsHeldIndex(seat)>=0 || salvage.HeldIndex(seat, salvage.Crew[seat].Selected) >= 0))
                { salvage.Request(EchoProtocol.Salvage.SalvageCommand.Drop); return true; }
                if (!EchoProtocol.Salvage.SalvageRunState.IsEquipmentSelected(gameObject)) return false;
            }
            var hunt = AlienHuntMission.Instance;
            if (hunt != null && hunt.TryDropLocal(gameObject)) return true;

            var fuelCell = EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(gameObject);
            if (fuelCell != null)
            {
                fuelCell.RequestDrop();
                return true;
            }

            var playerState = GetComponent<LobbyPlayerState>();
            if (playerState != null && playerState.CarriedCoreId.IsValid)
            {
                return RequestDropCarriedCore();
            }

            if (playerState != null && playerState.ToolId >= 1 && playerState.ToolId <= 6)
            {
                return RequestDropTeamTool();
            }

            return false;
        }

        public bool RequestDropTeamTool()
        {
            if (!Object.HasInputAuthority) return false;

            var playerState = GetComponent<LobbyPlayerState>();
            if (playerState == null
                || playerState.CarriedCoreId.IsValid
                || EchoProtocol.Salvage.SalvageRunState.IsIntegratedScannerTool(playerState.ToolId)
                || playerState.ToolId < 1
                || playerState.ToolId > 6)
            {
                return false;
            }

            RpcRequestDropTeamTool(NextSequence());
            return true;
        }

        public bool DropHeldItemsAuthoritative(PlayerRef actor)
        {
            bool droppedCore = DropCarriedCoreAuthoritative(actor);
            bool droppedTool = DropTeamToolAuthoritative(actor);
            return droppedCore || droppedTool;
        }

        public bool DropCarriedCoreAuthoritative(PlayerRef actor)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority || !actor.IsValid)
            {
                return false;
            }

            var state = GetComponent<LobbyPlayerState>();
            if (state == null)
            {
                return false;
            }

            if (state.CarriedCoreId.IsValid
                && Runner != null
                && Runner.TryFindObject(state.CarriedCoreId, out var coreObject)
                && coreObject != null
                && coreObject.TryGetComponent<NetworkPickupItem>(out var core))
            {
                GetAuthoritativeDropPose(out var dropPosition, out var dropRotation);
                return core.TryDrop(actor, dropPosition, dropRotation, state);
            }

            return false;
        }

        public bool DropTeamToolAuthoritative(PlayerRef actor)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority || !actor.IsValid)
            {
                return false;
            }

            var state = GetComponent<LobbyPlayerState>();
            if (state == null) return false;

            if (state.ToolId >= 1 && state.ToolId <= 6)
            {
                int toolId = state.ToolId;
                int remainingUses = state.TeamToolUsesRemaining;
                if (TrySpawnDroppedTeamToolAuthoritative(
                        toolId,
                        remainingUses,
                        out var pickupId))
                {
                    state.SetGameplayToolId(0);

                    ResetTeamToolRuntimeAuthoritative(
                        preserveCooldown: toolId == LobbyPlayerState.CoreStabilizerToolId);
                    MatchAuthorityRuntime.Instance?.RecordPhase8ToolDrop(
                        pickupId, actor, toolId, remainingUses, Runner.Tick.Raw);

                    return true;
                }
            }

            return false;
        }

        public bool DropTeamToolAuthoritative(PlayerRef actor, Vector3 forcedDropPosition)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority || !actor.IsValid)
            {
                return false;
            }

            var state = GetComponent<LobbyPlayerState>();
            if (state == null || state.ToolId < 1 || state.ToolId > 6)
            {
                return false;
            }

            int toolId = state.ToolId;
            int remainingUses = state.TeamToolUsesRemaining;
            GetAuthoritativeDropPose(toolId, out _, out var dropRotation);
            if (!TrySpawnDroppedTeamToolAuthoritative(
                    toolId,
                    remainingUses,
                    forcedDropPosition,
                    dropRotation,
                    out var pickupId))
            {
                return false;
            }

            state.SetGameplayToolId(0);

            ResetTeamToolRuntimeAuthoritative(
                preserveCooldown: toolId == LobbyPlayerState.CoreStabilizerToolId);
            MatchAuthorityRuntime.Instance?.RecordPhase8ToolDrop(
                pickupId, actor, toolId, remainingUses, Runner.Tick.Raw);

            return true;
        }

        public bool CanStartFirstAidReviveAuthoritative(LobbyPlayerState state)
        {
            if (AlienHuntMission.IsCarrying(gameObject) || NetworkPlayerFlashlight.IsResonating(gameObject)) return false;
            if (Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority
                || state == null
                || state.ToolId != LobbyPlayerState.FirstAidKitToolId)
            {
                return false;
            }

            if (EchoProtocol.Salvage.SalvageSite.IsActive
                && (state.TeamToolUsesRemaining <= 0 || !EchoProtocol.Salvage.SalvageRunState.AllowsToolUse(gameObject)))
                return false;

            var lifeState = GetComponent<NetworkPlayerLifeState>();
            return lifeState != null
                && NetworkPlayerLifeStateRules.CanInitiateAction(lifeState.Status);
        }

        public bool ConsumeFirstAidReviveAuthoritative(LobbyPlayerState state)
        {
            if (!CanStartFirstAidReviveAuthoritative(state))
            {
                return false;
            }

            if (!ConsumeGameplayTeamTool(state)) return false;
            FirstAidRevivesUsedThisMatch++;
            return true;
        }

        public bool RequestUseTeamTool()
        {
            var salvageScanner=GetComponent<EchoProtocol.Tools.Scanner.NetworkFieldScanner>();
            if(EchoProtocol.Salvage.SalvageSite.IsActive && salvageScanner!=null && salvageScanner.IsScannerEquipped())
                return _toolInputArmed && salvageScanner.CanUseScannerLocally() && salvageScanner.RequestScan();
            if (!EchoProtocol.Salvage.SalvageRunState.AllowsToolUse(gameObject)) return false;
            if (EchoProtocol.Salvage.SalvageSite.IsActive && EchoProtocol.Salvage.SalvagePhysicsInput.AimedGripCargo() != null)
                return false;
            if (!_toolInputArmed || UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Lobby"
                || PlayerInteractionControlLock.IsGameplayInputBlocked(gameObject)) return false;
            if (NetworkPlayerFlashlight.IsResonating(gameObject)) return false;
            bool isOnline = Runner != null && Runner.IsRunning && Object != null && Object.IsValid;
            if (isOnline && !Object.HasInputAuthority) return false;

            var playerState = GetComponent<LobbyPlayerState>();
            if (isOnline && (playerState == null || !playerState.IsGameplayPlayer || (playerState.CarriedCoreId.IsValid || AlienHuntMission.IsCarrying(gameObject)))) return false;
            var scanner = GetComponent<EchoProtocol.Tools.Scanner.NetworkFieldScanner>();
            if (scanner != null && scanner.IsScannerEquipped())
            {
                return scanner.RequestScan();
            }

            int toolId = (isOnline && playerState != null && playerState.ToolId > 0) ? playerState.ToolId : 0;
            var inv = GetComponent<PlayerInventory>();
            if (toolId == 0 && inv != null && inv.TeamToolSlot != null)
            {
                toolId = PlayerInventory.ResolveToolId(inv.TeamToolSlot);
            }

            if (toolId == 1 && scanner != null)
            {
                return scanner.RequestScan();
            }

            if (!IsDebugGodModeActive
                && toolId == LobbyPlayerState.CoreStabilizerToolId
                && GetCoreStabilizerCooldownRemaining() > 0f) return false;

            if (!isOnline)
            {
                return ExecuteTeamToolOffline(toolId, inv, playerState);
            }

            var targetId = default(NetworkId);
            var placementPosition = default(Vector3);

            if (playerState != null
                && playerState.ToolId == LobbyPlayerState.DoorJammerToolId)
            {
                if (TryDetectLocalDoorJammerTargetIntent(out var doorTargetId))
                {
                    targetId = doorTargetId;
                }
                else if (!TryResolveCameraPlacementSurface(out placementPosition))
                {
                    return false;
                }
            }
            else if (playerState != null
                     && playerState.ToolId == LobbyPlayerState.NoiseMakerToolId)
            {
                if (!TryResolveCameraPlacementSurface(out placementPosition))
                {
                    return false;
                }
            }
            else if (playerState != null
                     && playerState.ToolId == LobbyPlayerState.FirstAidKitToolId)
            {
                if (TryDetectReviveCandidate(out var allyLifeState) && allyLifeState != null && allyLifeState.Object != null)
                {
                    targetId = allyLifeState.Object.Id;
                    _currentReviveTarget = allyLifeState;
                }
                else
                {
                    // Salvage kits may heal their owner; other modes retain revive-only behavior.
                    if (!EchoProtocol.Salvage.SalvageSite.IsActive) return false;
                }
            }

            RpcRequestUseTeamTool(NextSequence(), targetId, placementPosition);
            return true;
        }

        private bool ExecuteTeamToolOffline(int toolId, PlayerInventory inv, LobbyPlayerState playerState)
        {
            string toolType = ToolTypeFor(toolId);
            if (toolType == "FIRST_AID_KIT")
            {
                var downState = GetComponent<PlayerDownState>();
                if (downState != null && downState.Health < 100f)
                {
                    downState.ApplyHeal(100f);
                    if (inv != null && inv.TeamToolSlot != null)
                    {
                        inv.TryRemove(inv.TeamToolSlot);
                    }
                    return true;
                }
                return false;
            }
            else if (toolType == "CORE_STABILIZER")
            {
                _offlineCoreStabilizerCooldownUntil = Time.time + CoreStabilizerRules.CooldownSeconds;
                if (_coreStabilizerPulseClip != null)
                {
                    EchoProtocol.Audio.GameAudioRuntime.AtPoint(_coreStabilizerPulseClip, transform.position, .45f);
                }
                return true;
            }
            else if (toolType == "DOOR_JAMMER")
            {
                if (CurrentCandidate is NetworkSlidingDoor door
                    && door.CanAcceptJammer())
                {
                    door.DeployJammerOffline(
                        gameObject);

                    if (playerState != null)
                    {
                        playerState.SetGameplayToolId(0);
                    }

                    if (inv != null
                        && inv.TeamToolSlot != null)
                    {
                        inv.TryRemove(
                            inv.TeamToolSlot);
                    }

                    return true;
                }

                if (!TryResolveFreeStandingDoorJammerPlacement(
                        out Vector3 position,
                        out Quaternion rotation))
                {
                    return false;
                }

                var prefab =
                    Resources.Load<GameObject>(
                        "Network/PF_DoorJammer");

                if (prefab == null)
                {
                    return false;
                }

                var instance =
                    Instantiate(
                        prefab,
                        position,
                        rotation);

                var jammer =
                    instance.GetComponent<
                        NetworkDoorJammer>();

                if (jammer == null)
                {
                    Destroy(instance);
                    return false;
                }

                jammer.InitializeOffline();

                if (playerState != null)
                {
                    playerState.SetGameplayToolId(0);
                }

                if (inv != null
                    && inv.TeamToolSlot != null)
                {
                    inv.TryRemove(
                        inv.TeamToolSlot);
                }

                return true;
            }
            return false;
        }

        public bool RequestHelpPing()
        {
            if (!Object.HasInputAuthority) return false;
            RpcRequestHelpPing(NextSequence());
            return true;
        }

        public bool RequestInteraction(NetworkInteractable target)
        {
            if (NetworkPlayerFlashlight.IsResonating(gameObject)) return false;
            if (!Object.HasInputAuthority)
            {
                CompleteLocally(default, 0, InteractionValidationResult.NotInputAuthority);
                return false;
            }
            if (target == null || target.Object == null || !target.Object.IsValid)
            {
                CompleteLocally(default, 0, InteractionValidationResult.InvalidTarget);
                return false;
            }

            if (target.Object.Id == _lastRequestedTargetId && Time.time - _lastInteractionRequestTime < 0.25f)
            {
                return false;
            }

            _lastRequestedTargetId = target.Object.Id;
            _lastInteractionRequestTime = Time.time;

            var command = new InteractionCommand(target.Object.Id, NextSequence());
            RpcRequestInteraction(command.TargetId, command.Sequence);
            RuntimeLog.Log(RuntimeLogCategory.Interaction, $"[Interaction] Sent target={command.TargetId}, sequence={command.Sequence}.");
            return true;
        }

        private bool TryDetectCandidate(out NetworkInteractable candidate)
        {
            var ray = GetLocalDetectionRay();
            float detectionDistance =
                IsDoorJammerEquipped()
                    ? GetDoorJammerInteractionDistance()
                    : _localDetectionDistance;

            if (Physics.Raycast(
                    ray,
                    out var hit,
                    detectionDistance,
                    _interactionLayers,
                    QueryTriggerInteraction.Collide))
            {
                candidate = hit.collider.GetComponentInParent<NetworkInteractable>();
                return candidate != null;
            }

            candidate = null;
            return false;
        }

        private bool TryDetectHidingSpot(out HidingSpot hidingSpot)
        {
            var ray = GetLocalDetectionRay();

            if (Physics.Raycast(
                    ray,
                    out var hit,
                    _localDetectionDistance,
                    _interactionLayers,
                    QueryTriggerInteraction.Collide))
            {
                hidingSpot = hit.collider.GetComponentInParent<HidingSpot>();
                return hidingSpot != null;
            }

            hidingSpot = null;
            return false;
        }

        private bool TryDetectReviveCandidate(out NetworkPlayerLifeState lifeState)
        {
            var ray = GetLocalDetectionRay();
            if (Physics.Raycast(
                    ray,
                    out var hit,
                    _localDetectionDistance,
                    _interactionLayers,
                    QueryTriggerInteraction.Collide))
            {
                lifeState = hit.collider.GetComponentInParent<NetworkPlayerLifeState>();
                return lifeState != null && lifeState.Object != Object;
            }

            lifeState = null;
            return false;
        }

        private bool TryDetectLocalDoorJammerTargetIntent(out NetworkId targetId)
        {
            float detectionDistance =
                GetDoorJammerInteractionDistance();

            if (CurrentCandidate is NetworkSlidingDoor candidateDoor
                && candidateDoor.Object != null
                && candidateDoor.Object.Id.IsValid
                && candidateDoor.CanAcceptJammer())
            {
                targetId = candidateDoor.Object.Id;
                return true;
            }

            targetId = default;
            var ray = GetLocalDetectionRay();
            if (Physics.Raycast(
                    ray,
                    out var hit,
                    detectionDistance,
                    _interactionLayers,
                    QueryTriggerInteraction.Collide))
            {
                var door = hit.collider.GetComponentInParent<NetworkSlidingDoor>();
                if (door != null && door.Object != null && door.Object.Id.IsValid)
                {
                    targetId = door.Object.Id;
                    return true;
                }
            }

            var hits = Physics.SphereCastAll(ray, 0.5f, detectionDistance, _interactionLayers, QueryTriggerInteraction.Collide);
            for (int i = 0; i < hits.Length; i++)
            {
                var door = hits[i].collider.GetComponentInParent<NetworkSlidingDoor>();
                if (door != null && door.Object != null && door.Object.Id.IsValid && door.CanAcceptJammer())
                {
                    targetId = door.Object.Id;
                    return true;
                }
            }

            return false;
        }

        private Ray GetLocalDetectionRay()
        {
            if (_rayOrigin != null)
            {
                return new Ray(_rayOrigin.position, _rayOrigin.forward);
            }

            var mainCamera = Camera.main;
            return mainCamera != null
                ? mainCamera.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f))
                : new Ray(transform.position, transform.forward);
        }

        private bool TryResolveCameraPlacementSurface(out Vector3 position)
        {
            position = default;

            Ray ray = GetLocalDetectionRay();
            RaycastHit[] hits = Physics.RaycastAll(
                ray,
                Mathf.Infinity,
                _interactionLayers,
                QueryTriggerInteraction.Ignore);

            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit hit = hits[i];

                if (hit.collider == null || IsSelfCollider(hit.collider))
                {
                    continue;
                }

                if (Vector3.Dot(hit.normal, Vector3.up) < 0.5f)
                {
                    return false;
                }

                position = hit.point;
                return true;
            }

            return false;
        }

        private bool TryValidateRequestedPlacementSurface(
            Vector3 requestedPosition,
            out Vector3 validatedPosition)
        {
            validatedPosition = default;

            Vector3 origin = GetAuthoritativeInteractionOrigin();
            Vector3 delta = requestedPosition - origin;
            float distance = delta.magnitude;

            if (distance <= 0.01f)
            {
                return false;
            }

            Vector3 direction = delta / distance;
            RaycastHit[] hits = Physics.RaycastAll(
                origin,
                direction,
                distance + 0.5f,
                _interactionLayers,
                QueryTriggerInteraction.Ignore);

            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

            for (int i = 0; i < hits.Length; i++)
            {
                RaycastHit hit = hits[i];

                if (hit.collider == null || IsSelfCollider(hit.collider))
                {
                    continue;
                }

                if (Vector3.Dot(hit.normal, Vector3.up) < 0.5f)
                {
                    return false;
                }

                if ((hit.point - requestedPosition).sqrMagnitude > 0.75f * 0.75f)
                {
                    return false;
                }

                validatedPosition = hit.point;
                return true;
            }

            return false;
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestRevive(NetworkId targetId, uint sequence, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester))
            {
                return;
            }

            var result = ValidateRequester(requester, sequence);
            if (result == InteractionValidationResult.Accepted)
            {
                // Server-side guard: only FAK holders may revive.
                var requesterState = GetComponent<LobbyPlayerState>();
                if (!CanStartFirstAidReviveAuthoritative(requesterState))
                {
                    result = InteractionValidationResult.MedkitRequired;
                }
                else if (!Runner.TryFindObject(targetId, out var targetObject)
                    || targetObject == null
                    || !targetObject.TryGetComponent<NetworkPlayerLifeState>(out var targetLifeState))
                {
                    result = InteractionValidationResult.InvalidTarget;
                }
                else if (!targetLifeState.TryStartRevive(requester))
                {
                    result = Vector3.SqrMagnitude(transform.position - targetLifeState.transform.position)
                             > _localDetectionDistance * _localDetectionDistance
                        ? InteractionValidationResult.ReviveOutOfRange
                        : InteractionValidationResult.InvalidTargetState;
                }
            }

            if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
            RuntimeLog.Log(
                RuntimeLogCategory.Interaction,
                $"[LifeState] Revive request reviver={requester}, target={targetId}, " +
                $"sequence={sequence}, result={result}.");
            RpcInteractionResult(requester, targetId, sequence, (int)result);
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestCancelRevive(NetworkId targetId, uint sequence, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester))
            {
                return;
            }

            var result = ValidateRequester(requester, sequence);
            if (result == InteractionValidationResult.Accepted)
            {
                if (!Runner.TryFindObject(targetId, out var targetObject)
                    || targetObject == null
                    || !targetObject.TryGetComponent<NetworkPlayerLifeState>(out var targetLifeState))
                {
                    result = InteractionValidationResult.InvalidTarget;
                }
                else if (!targetLifeState.TryCancelRevive(requester))
                {
                    result = InteractionValidationResult.InvalidTargetState;
                }
            }

            if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
            RpcInteractionResult(requester, targetId, sequence, (int)result);
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestDropCarriedCore(uint sequence, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester))
            {
                return;
            }

            var result = ValidateRequester(requester, sequence);
            var playerState = GetComponent<LobbyPlayerState>();
            var coreId = playerState != null ? playerState.CarriedCoreId : default;
            if (result == InteractionValidationResult.Accepted
                && coreId.IsValid
                && Runner.TryFindObject(coreId, out var coreObject)
                && coreObject.TryGetComponent<NetworkPickupItem>(out var core))
            {
                GetAuthoritativeDropPose(out var dropPosition, out var dropRotation);
                result = core.TryDrop(requester, dropPosition, dropRotation, playerState)
                    ? InteractionValidationResult.Accepted
                    : InteractionValidationResult.InvalidTargetState;
            }
            else if (result == InteractionValidationResult.Accepted)
            {
                result = InteractionValidationResult.InvalidTarget;
            }

            if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
            RpcInteractionResult(requester, coreId, sequence, (int)result);
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestDropTeamTool(uint sequence, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester))
            {
                RuntimeLog.Log(
                    RuntimeLogCategory.Interaction,
                    $"TT_DROP_RPC_REJECT|source={info.Source}|owner={Object.InputAuthority}|sequence={sequence}|reason=UnresolvedRequester");
                return;
            }

            uint previousProcessed = LastProcessedSequence;
            var result = ValidateRequester(requester, sequence);
            var state = GetComponent<LobbyPlayerState>();
            var targetId = default(NetworkId);
            var droppedToolId = state != null ? state.ToolId : 0;
            var droppedUses = state != null ? state.TeamToolUsesRemaining : 0;
            if (result == InteractionValidationResult.Accepted)
            {
                var lifeState = GetComponent<NetworkPlayerLifeState>();
                if (lifeState != null && !lifeState.CanInitiateAction)
                {
                    result = InteractionValidationResult.InvalidRequester;
                }
                else if (state == null || state.CarriedCoreId.IsValid || AlienHuntMission.IsCarrying(gameObject))
                {
                    result = InteractionValidationResult.InvalidTargetState;
                }
                else if (state.ToolId < 1 || state.ToolId > 6)
                {
                    result = InteractionValidationResult.InvalidTargetState;
                }
                else if (!TrySpawnDroppedTeamToolAuthoritative(
                             state.ToolId,
                             state.TeamToolUsesRemaining,
                             out targetId))
                {
                    result = InteractionValidationResult.InvalidTarget;
                }
                else
                {
                    state.SetGameplayToolId(0);

                    ResetTeamToolRuntimeAuthoritative(
                        preserveCooldown: droppedToolId == LobbyPlayerState.CoreStabilizerToolId);
                    MatchAuthorityRuntime.Instance?.RecordPhase8ToolDrop(
                        targetId, requester, droppedToolId, droppedUses, Runner.Tick.Raw);
                }
            }

            if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
            RuntimeLog.Log(
                RuntimeLogCategory.Interaction,
                $"TT_DROP_RPC_RESULT|requester={requester}|object={Object.Id}|sequence={sequence}|previousProcessed={previousProcessed}|lastProcessed={LastProcessedSequence}|tool={state?.ToolId}|result={result}");
            RpcInteractionResult(requester, targetId, sequence, (int)result);
        }

        private bool TrySpawnDroppedTeamToolAuthoritative(
            int toolId,
            int remainingUses,
            out NetworkId pickupId)
        {
            GetAuthoritativeDropPose(toolId, out var dropPosition, out var dropRotation);
            return TrySpawnDroppedTeamToolAuthoritative(
                toolId,
                remainingUses,
                dropPosition,
                dropRotation,
                out pickupId);
        }

        public bool RestoreSalvageStoredTool(int toolId,int uses,Vector3 position,Quaternion rotation)
        {
            var run=EchoProtocol.Salvage.SalvageRunState.Instance;
            return EchoProtocol.Salvage.SalvageSite.IsActive && Object!=null && Object.IsValid && Object.HasStateAuthority
                && run!=null && run.Site.Contains(position) && toolId is >=2 and <=4
                && TrySpawnDroppedTeamToolAuthoritative(toolId,uses,position,rotation,out _);
        }
        private bool TrySpawnDroppedTeamToolAuthoritative(
            int toolId,
            int remainingUses,
            Vector3 dropPosition,
            Quaternion dropRotation,
            out NetworkId pickupId)
        {
            pickupId = default;
            var prefab = TeamToolPickupPrefabFor(toolId);
            if (prefab == null || Runner == null || EchoProtocol.Salvage.SalvageRunState.IsIntegratedScannerTool(toolId))
            {
                return false;
            }

            var pickupObject = Runner.Spawn(prefab, dropPosition, dropRotation,
                onBeforeSpawned: (_, spawned) =>
                {
                    if (toolId != LobbyPlayerState.CoreStabilizerToolId) return;
                    // The drop pose is the floor plus clearance, not necessarily the mesh pivot.
                    // Correct before Spawned captures the replicated world position.
                    float bottom = float.PositiveInfinity;
                    foreach (var renderer in spawned.GetComponentsInChildren<Renderer>(true))
                    {
                        if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer)) continue;
                        bottom = Mathf.Min(bottom, renderer.bounds.min.y);
                    }
                    if (!float.IsInfinity(bottom))
                        spawned.transform.position += Vector3.up * (dropPosition.y - bottom);
                });
            if (pickupObject == null)
            {
                return false;
            }

            if (pickupObject.TryGetComponent<NetworkTeamToolPickup>(out var teamToolPickup))
            {
                if (teamToolPickup.ToolId != toolId)
                {
                    Runner.Despawn(pickupObject);
                    return false;
                }

                teamToolPickup.SetRemainingUsesAuthoritative(remainingUses);
            }
            else if (pickupObject.TryGetComponent<NetworkToolPickup>(
                         out var scannerPickup) &&
                     scannerPickup.ToolId == toolId)
            {
                scannerPickup.SetRemainingUsesAuthoritative(remainingUses);
            }
            else
            {
                Runner.Despawn(pickupObject);
                return false;
            }

            pickupId = pickupObject.Id;
            return true;
        }

        public bool TryTransferTeamToolToMonster(NetworkId monsterId, out NetworkId pickupId)
        {
            pickupId = default;
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority || !monsterId.IsValid) return false;
            var state = GetComponent<LobbyPlayerState>();
            if (state == null || state.ToolId <= 0) return false;
            if (!TrySpawnDroppedTeamToolAuthoritative(state.ToolId, state.TeamToolUsesRemaining,
                    transform.position, Quaternion.identity, out pickupId)) return false;
            if (!Runner.TryFindObject(pickupId, out var pickup) || !pickup.TryGetComponent<NetworkInteractable>(out var interactable))
            {
                if (pickup != null) Runner.Despawn(pickup);
                pickupId = default;
                return false;
            }
            // The stolen pickup is a new network instance. Record its parent before the
            // carrier and causal-impact events inspect the authoritative tool lineage.
            MatchAuthorityRuntime.Instance?.RecordPhase8ToolDrop(
                pickupId, Object.InputAuthority, state.ToolId, state.TeamToolUsesRemaining, Runner.Tick.Raw);
            interactable.BeginMonsterCarryAuthoritative(monsterId);
            bool preserveCooldown =
                state.ToolId == LobbyPlayerState.CoreStabilizerToolId;
            state.SetGameplayToolId(0);
            ResetTeamToolRuntimeAuthoritative(
                preserveCooldown: preserveCooldown);
            return true;
        }

        private NetworkObject TeamToolPickupPrefabFor(int toolId)
        {
            return _teamToolPickupCatalog != null ? _teamToolPickupCatalog.GetPrefab(toolId) : null;
        }

        private void GetAuthoritativeDropPose(out Vector3 position, out Quaternion rotation)
        {
            GetAuthoritativeDropPose(0, out position, out rotation);
        }

        private void GetAuthoritativeDropPose(int toolId, out Vector3 position, out Quaternion rotation)
        {
            Transform directionSource = _rayOrigin != null ? _rayOrigin : transform;
            ItemDropPlacementUtility.GetFloorSnappedPose(
                transform,
                directionSource,
                1.25f,
                0.05f,
                out position,
                out rotation);

            if (toolId == LobbyPlayerState.FieldScannerToolId)
            {
                rotation = Quaternion.Euler(90f, rotation.eulerAngles.y, 0f);
            }
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestUseTeamTool(
            uint sequence,
            NetworkId targetId,
            Vector3 placementPosition,
            RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester)
                || ValidateRequester(requester, sequence) != InteractionValidationResult.Accepted)
            {
                return;
            }

            var state = GetComponent<LobbyPlayerState>();
            if (!EchoProtocol.Salvage.SalvageRunState.AllowsToolUse(gameObject)
                || AlienHuntMission.IsCarrying(gameObject) || (state != null && state.CarriedCoreId.IsValid))
            {
                return;
            }

            if (state != null
                && state.ToolId > 0
                && (IsDebugGodModeActive
                    || TeamToolCooldown.ExpiredOrNotRunning(Runner)))
            {
                var toolType = ToolTypeFor(state.ToolId);
                if (toolType != null)
                {
                    if (toolType == "FIELD_SCANNER")
                    {
                        if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
                        RpcInteractionResult(
                            requester,
                            targetId,
                            sequence,
                            (int)InteractionValidationResult.InvalidTargetState);
                        return;
                    }

                    if (toolType == "FIRST_AID_KIT")
                    {
                        var fakResult = TryUseFirstAidKitAuthoritative(requester, state, targetId);
                        if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
                        RpcInteractionResult(requester, targetId, sequence, (int)fakResult);
                        return;
                    }

                    if (toolType == "NOISE_MAKER")
                    {
                        var noiseMakerResult = TryUseNoiseMakerAuthoritative(
                            requester,
                            state,
                            placementPosition);
                        if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
                        RpcInteractionResult(requester, targetId, sequence, (int)noiseMakerResult);
                        return;
                    }

                    if (toolType == "DOOR_JAMMER")
                    {
                        var jammerResult =
                            targetId.IsValid
                                ? TryDeployDoorJammerAuthoritative(
                                    requester,
                                    state,
                                    targetId)
                                : TryDeployFreeStandingDoorJammerAuthoritative(
                                    requester,
                                    state,
                                    placementPosition);
                        if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
                        RpcInteractionResult(requester, targetId, sequence, (int)jammerResult);
                        return;
                    }

                    if (toolType == "CORE_STABILIZER")
                    {
                        TeamToolOrdinal++;
                        MatchAuthorityRuntime.Instance?.RecordTeamToolUsed(
                            requester,
                            $"player:{Object.Id}:tool:{TeamToolOrdinal}",
                            toolType);
                        SetTeamToolCooldown(CoreStabilizerRules.CooldownSeconds);
                        CoreStabilizerActiveTimer = TickTimer.CreateFromSeconds(
                            Runner, CoreStabilizerRules.DurationSeconds);
                        UpdateCoreStabilizerAuthoritative();
                        bool stabilizedAny = _stabilizerBuffedPlayers.Count > 0;

                        // RPC targets All, including this host. Present exactly once on every peer.
                        RpcPlayCoreStabilizerFeedback(transform.position, stabilizedAny);
                    }
                }
            }

            if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
        }

        private InteractionValidationResult TryUseFirstAidKitAuthoritative(
            PlayerRef requester,
            LobbyPlayerState state,
            NetworkId targetId)
        {
            if (!CanStartFirstAidReviveAuthoritative(state))
            {
                return InteractionValidationResult.InvalidRequester;
            }

            var selfLifeState = GetComponent<NetworkPlayerLifeState>();
            if (selfLifeState == null || !NetworkPlayerLifeStateRules.CanInitiateAction(selfLifeState.Status))
            {
                return InteractionValidationResult.InvalidRequester;
            }

            NetworkPlayerLifeState targetLife = null;
            if (targetId.IsValid && targetId != Object.Id && Runner != null && Runner.TryFindObject(targetId, out var targetObj) && targetObj != null)
            {
                targetLife = targetObj.GetComponent<NetworkPlayerLifeState>();
            }

            // Case 1: Target ally is Downed → Revive ally (FAK is the only way to revive)
            if (targetLife != null && targetLife.Status == NetworkPlayerLifeStatus.Downed)
            {
                if (Vector3.Distance(transform.position, targetLife.transform.position) <= 4f)
                {
                    if (targetLife.TryStartRevive(requester))
                    {
                        TeamToolOrdinal++;
                        MatchAuthorityRuntime.Instance?.RecordTeamToolUsed(
                            requester,
                            $"player:{Object.Id}:tool:{TeamToolOrdinal}",
                            "FIRST_AID_KIT");
                        SetTeamToolCooldown(2f);
                        return InteractionValidationResult.Accepted;
                    }
                }
                return InteractionValidationResult.OutOfRange;
            }

            if(EchoProtocol.Salvage.SalvageSite.IsActive && !targetId.IsValid
                && selfLifeState.TryHeal(state.TeamToolUsesRemaining==2?100:50))
            {ConsumeGameplayTeamTool(state);SetTeamToolCooldown(2f);return InteractionValidationResult.Accepted;}
            // Other modes keep revive-only first aid.
            return InteractionValidationResult.InvalidTargetState;
        }

        private InteractionValidationResult TryUseNoiseMakerAuthoritative(
            PlayerRef requester,
            LobbyPlayerState state,
            Vector3 requestedPlacementPosition)
        {
            if (!Object.HasStateAuthority || state == null || state.ToolId != 2)
            {
                return InteractionValidationResult.InvalidRequester;
            }

            if (Runner == null)
            {
                return InteractionValidationResult.InvalidTarget;
            }

            if (!TryResolveNoiseMakerPlacement(
                    requestedPlacementPosition,
                    out var beaconPos))
            {
                return InteractionValidationResult.InvalidTarget;
            }

            var networkPrefab = _noiseMakerBeaconPrefab != null
                ? _noiseMakerBeaconPrefab.GetComponent<NetworkObject>()
                : null;
            if (networkPrefab == null)
            {
                return InteractionValidationResult.InvalidTarget;
            }

            var beaconObject = Runner.Spawn(
                networkPrefab,
                beaconPos,
                Quaternion.identity);
            if (beaconObject == null
                || !beaconObject.TryGetComponent<NoiseMakerBeacon>(out var beacon))
            {
                if (beaconObject != null)
                {
                    Runner.Despawn(beaconObject);
                }

                return InteractionValidationResult.InvalidTarget;
            }

            TeamToolOrdinal++;

            beacon.Initialize(
                requester,
                $"{Object.Id}:noise-maker:{TeamToolOrdinal}",
                0L);

            MatchAuthorityRuntime.Instance?.RecordTeamToolUsed(
                requester,
                $"player:{Object.Id}:tool:{TeamToolOrdinal}",
                "NOISE_MAKER");
            SetTeamToolCooldown(5f);
            ConsumeGameplayTeamTool(state);
            return InteractionValidationResult.Accepted;
        }

        public bool TryGetNoiseMakerPlacementPreview(out Vector3 position)
        {
            position = default;

            if (!IsNoiseMakerPreviewActive)
            {
                return false;
            }

            if (Object != null
                && Object.IsValid
                && !Object.HasInputAuthority)
            {
                return false;
            }

            if (PlayerInteractionControlLock.IsGameplayInputBlocked(gameObject))
            {
                return false;
            }

            var state = GetComponent<LobbyPlayerState>();
            var inventory = GetComponent<PlayerInventory>();
            int toolId =
                state != null && state.ToolId > 0
                    ? state.ToolId
                    : inventory != null
                        ? PlayerInventory.ResolveToolId(inventory.TeamToolSlot)
                        : 0;

            if (toolId != LobbyPlayerState.NoiseMakerToolId)
            {
                return false;
            }

            if (AlienHuntMission.IsCarrying(gameObject) || (state != null && state.CarriedCoreId.IsValid))
            {
                return false;
            }

            return TryResolveNoiseMakerPlacement(out position);
        }

        public bool TryGetDoorJammerPlacementPreview(
            out Vector3 position,
            out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;

            if (!IsDoorJammerPreviewActive)
            {
                return false;
            }

            if (Object != null
                && Object.IsValid
                && !Object.HasInputAuthority)
            {
                return false;
            }

            if (PlayerInteractionControlLock
                .IsGameplayInputBlocked(gameObject))
            {
                return false;
            }

            var state =
                GetComponent<LobbyPlayerState>();

            var inventory =
                GetComponent<PlayerInventory>();

            int toolId =
                state != null
                && state.ToolId > 0
                    ? state.ToolId
                    : inventory != null
                        ? PlayerInventory.ResolveToolId(
                            inventory.TeamToolSlot)
                        : 0;

            if (toolId
                != LobbyPlayerState.DoorJammerToolId)
            {
                return false;
            }

            if (state != null
                && state.CarriedCoreId.IsValid)
            {
                return false;
            }

            if (CurrentCandidate
                    is NetworkSlidingDoor door
                && door.CanAcceptJammer())
            {
                door.TryGetJammerPlacement(
                    out position,
                    out rotation);

                return true;
            }

            return TryResolveFreeStandingDoorJammerPlacement(
                out position,
                out rotation);
        }

        private bool TryResolveNoiseMakerPlacement(
            out Vector3 position)
        {
            position = default;

            if (!TryResolveCameraPlacementSurface(out Vector3 surfacePosition))
            {
                return false;
            }

            return TryBuildNoiseMakerPlacement(surfacePosition, out position);
        }

        private bool TryResolveNoiseMakerPlacement(
            Vector3 requestedPosition,
            out Vector3 position)
        {
            position = default;

            if (!TryValidateRequestedPlacementSurface(
                    requestedPosition,
                    out Vector3 surfacePosition))
            {
                return false;
            }

            return TryBuildNoiseMakerPlacement(surfacePosition, out position);
        }

        private bool TryBuildNoiseMakerPlacement(
            Vector3 surfacePosition,
            out Vector3 position)
        {
            position = surfacePosition + Vector3.up * 0.05f;

            Vector3 checkCenter =
                position
                + Vector3.up * 0.22f;

            Collider[] overlaps =
                Physics.OverlapSphere(
                    checkCenter,
                    0.18f,
                    ~0,
                    QueryTriggerInteraction.Ignore);

            for (int i = 0;
                 i < overlaps.Length;
                 i++)
            {
                Collider overlap =
                    overlaps[i];

                if (overlap == null
                    || IsSelfCollider(overlap))
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        private InteractionValidationResult
            TryDeployFreeStandingDoorJammerAuthoritative(
                PlayerRef requester,
                LobbyPlayerState state,
                Vector3 requestedPlacementPosition)
        {
            if (!Object.HasStateAuthority
                || state == null
                || state.ToolId
                    != LobbyPlayerState.DoorJammerToolId)
            {
                return InteractionValidationResult.InvalidRequester;
            }

            if (Runner == null
                || !TryResolveFreeStandingDoorJammerPlacement(
                    requestedPlacementPosition,
                    out Vector3 position,
                    out Quaternion rotation))
            {
                return InteractionValidationResult.InvalidTarget;
            }

            var prefab =
                Resources.Load<NetworkObject>(
                    "Network/PF_DoorJammer");

            if (prefab == null)
            {
                return InteractionValidationResult.InvalidTarget;
            }

            var jammerObject =
                Runner.Spawn(
                    prefab,
                    position,
                    rotation);

            if (jammerObject == null
                || !jammerObject.TryGetComponent<
                    NetworkDoorJammer>(
                    out var jammer))
            {
                if (jammerObject != null)
                {
                    Runner.Despawn(jammerObject);
                }

                return InteractionValidationResult.InvalidTarget;
            }

            if (!jammer.InitializeFreeStandingAuthoritative())
            {
                Runner.Despawn(jammerObject);
                return InteractionValidationResult.InvalidTargetState;
            }

            TeamToolOrdinal++;

            MatchAuthorityRuntime.Instance
                ?.RecordTeamToolUsed(
                    requester,
                    $"player:{Object.Id}:tool:{TeamToolOrdinal}",
                    "DOOR_JAMMER");

            SetTeamToolCooldown(5f);

            jammer.RecordV02Deployment(requester, $"player:{Object.Id}:tool:{TeamToolOrdinal}");
            ConsumeGameplayTeamTool(state);

            return InteractionValidationResult.Accepted;
        }

        private bool TryResolveFreeStandingDoorJammerPlacement(
            out Vector3 position,
            out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;

            if (!TryResolveCameraPlacementSurface(out Vector3 surfacePosition))
            {
                return false;
            }

            return TryBuildFreeStandingDoorJammerPlacement(
                surfacePosition,
                out position,
                out rotation);
        }

        private bool TryResolveFreeStandingDoorJammerPlacement(
            Vector3 requestedPosition,
            out Vector3 position,
            out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;

            if (!TryValidateRequestedPlacementSurface(
                    requestedPosition,
                    out Vector3 surfacePosition))
            {
                return false;
            }

            return TryBuildFreeStandingDoorJammerPlacement(
                surfacePosition,
                out position,
                out rotation);
        }

        private bool TryBuildFreeStandingDoorJammerPlacement(
            Vector3 surfacePosition,
            out Vector3 position,
            out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;

            Vector3 forward =
                Vector3.ProjectOnPlane(
                    surfacePosition - transform.position,
                    Vector3.up);

            if (forward.sqrMagnitude < 0.001f)
            {
                forward =
                    Vector3.ProjectOnPlane(
                        transform.forward,
                        Vector3.up);
            }

            if (forward.sqrMagnitude < 0.001f)
            {
                return false;
            }

            forward.Normalize();

            rotation =
                Quaternion.LookRotation(
                    forward,
                    Vector3.up)
                * Quaternion.Euler(
                    0f,
                    90f,
                    0f);

            position =
                surfacePosition
                + Vector3.up * 1.75f;

            Collider[] overlaps =
                Physics.OverlapBox(
                    position,
                    DoorJammerPlacementCheckHalfExtents,
                    rotation,
                    ~0,
                    QueryTriggerInteraction.Ignore);

            for (int i = 0; i < overlaps.Length; i++)
            {
                Collider overlap =
                    overlaps[i];

                if (overlap == null
                    || overlap.transform == transform
                    || overlap.transform.IsChildOf(transform))
                {
                    continue;
                }

                return false;
            }

            return true;
        }

        private bool IsDoorJammerEquipped()
        {
            var state = GetComponent<LobbyPlayerState>();
            if (state != null && state.ToolId > 0)
            {
                return state.ToolId == LobbyPlayerState.DoorJammerToolId;
            }

            var inventory = GetComponent<PlayerInventory>();
            return inventory != null
                && PlayerInventory.ResolveToolId(inventory.TeamToolSlot)
                    == LobbyPlayerState.DoorJammerToolId;
        }

        private float GetDoorJammerInteractionDistance()
        {
            return Mathf.Max(
                _localDetectionDistance,
                DoorJammerInteractionDistance);
        }

        private InteractionValidationResult TryDeployDoorJammerAuthoritative(
            PlayerRef requester,
            LobbyPlayerState state,
            NetworkId targetId)
        {
            if (!Object.HasStateAuthority || state == null || state.ToolId != 4)
            {
                return InteractionValidationResult.InvalidRequester;
            }

            var targetResult = TryResolveDoorJammerTargetAuthoritative(targetId, out var door);
            if (targetResult != InteractionValidationResult.Accepted)
            {
                return targetResult;
            }

            if (!door.CanAcceptJammer())
            {
                return InteractionValidationResult.InvalidTargetState;
            }

            var prefab = door.DoorJammerPrefab != null
                ? door.DoorJammerPrefab
                : Resources.Load<NetworkObject>("Network/PF_DoorJammer");
            if (prefab == null || Runner == null)
            {
                return InteractionValidationResult.InvalidTarget;
            }

            door.TryGetJammerPlacement(out var position, out var rotation);
            var jammerObject = Runner.Spawn(prefab, position, rotation);
            if (jammerObject == null || !jammerObject.TryGetComponent<NetworkDoorJammer>(out var jammer))
            {
                if (jammerObject != null)
                {
                    Runner.Despawn(jammerObject);
                }

                return InteractionValidationResult.InvalidTarget;
            }

            if (!door.TryAttachJammerAuthoritative(jammer))
            {
                Runner.Despawn(jammerObject);
                return InteractionValidationResult.InvalidTargetState;
            }

            TeamToolOrdinal++;
            MatchAuthorityRuntime.Instance?.RecordTeamToolUsed(
                requester,
                $"player:{Object.Id}:tool:{TeamToolOrdinal}",
                "DOOR_JAMMER");
            SetTeamToolCooldown(5f);
            jammer.RecordV02Deployment(requester, $"player:{Object.Id}:tool:{TeamToolOrdinal}");
            ConsumeGameplayTeamTool(state);
            return InteractionValidationResult.Accepted;
        }

        private InteractionValidationResult TryResolveDoorJammerTargetAuthoritative(
            NetworkId targetId,
            out NetworkSlidingDoor door)
        {
            door = null;
            if (Runner == null
                || !targetId.IsValid
                || !Runner.TryFindObject(targetId, out var targetObject)
                || targetObject == null
                || !targetObject.TryGetComponent(out door))
            {
                return InteractionValidationResult.InvalidTarget;
            }

            if (!IsDoorJammerTargetInAuthoritativeRange(door))
            {
                return InteractionValidationResult.OutOfRange;
            }

            return HasUnobstructedDoorJammerInteraction(door)
                ? InteractionValidationResult.Accepted
                : InteractionValidationResult.InvalidTarget;
        }

        private bool IsDoorJammerTargetInAuthoritativeRange(NetworkSlidingDoor door)
        {
            var playerPosition = transform.position;
            var targetPoint = GetClosestDoorInteractionPoint(door, playerPosition);
            float interactionDistance =
                GetDoorJammerInteractionDistance();
            return Vector3.SqrMagnitude(targetPoint - playerPosition)
                   <= interactionDistance * interactionDistance;
        }

        private bool HasUnobstructedDoorJammerInteraction(NetworkSlidingDoor door)
        {
            var origin = GetAuthoritativeInteractionOrigin();
            var targetPoint = GetClosestDoorInteractionPoint(door, origin);
            var direction = targetPoint - origin;
            var distance = direction.magnitude;
            if (distance <= Mathf.Epsilon)
            {
                return true;
            }

            var hits = Physics.RaycastAll(
                origin,
                direction / distance,
                distance,
                _interactionLayers,
                QueryTriggerInteraction.Collide);
            Array.Sort(hits, (a, b) => a.distance.CompareTo(b.distance));

            for (var i = 0; i < hits.Length; i++)
            {
                var hitCollider = hits[i].collider;
                if (hitCollider == null || IsSelfCollider(hitCollider))
                {
                    continue;
                }

                return hitCollider.GetComponentInParent<NetworkSlidingDoor>() == door;
            }

            return true;
        }

        private Vector3 GetAuthoritativeInteractionOrigin()
        {
            return _rayOrigin != null
                ? _rayOrigin.position
                : transform.position + Vector3.up * 1.5f;
        }

        private Vector3 GetClosestDoorInteractionPoint(NetworkSlidingDoor door, Vector3 origin)
        {
            var colliders = door.GetComponentsInChildren<Collider>(true);
            var hasCollider = false;
            var closestPoint = door.transform.position;
            var closestDistance = float.PositiveInfinity;
            for (var i = 0; i < colliders.Length; i++)
            {
                var collider = colliders[i];
                if (collider == null || (collider.isTrigger && !collider.gameObject.name.Contains("Interaction")))
                {
                    continue;
                }

                var point = collider.ClosestPoint(origin);
                var distance = Vector3.SqrMagnitude(point - origin);
                if (!hasCollider || distance < closestDistance)
                {
                    hasCollider = true;
                    closestDistance = distance;
                    closestPoint = point;
                }
            }

            return closestPoint;
        }

        private bool IsSelfCollider(Collider candidate)
        {
            return candidate.transform == transform || candidate.transform.IsChildOf(transform);
        }

        private bool ConsumeGameplayTeamTool(LobbyPlayerState state)
        {
            if (state == null)
            {
                return false;
            }

            if (IsDebugGodModeActive && (state.ToolId != LobbyPlayerState.FirstAidKitToolId
                || !EchoProtocol.Salvage.SalvageSite.IsActive))
            {
                return true;
            }

            int consumedToolId = state.ToolId;
            if (!state.ConsumeTeamToolUseAuthoritative())
            {
                return false;
            }

            bool fullyConsumed = state.ToolId == 0;
            if (Object != null && Object.IsValid && Object.HasStateAuthority && Runner != null)
            {
                MatchAuthorityRuntime.Instance?.RecordPhase8ToolUse(
                    Object.InputAuthority, consumedToolId, state.TeamToolUsesRemaining,
                    fullyConsumed, Runner.Tick.Raw);
            }

            if (!fullyConsumed)
            {
                return true;
            }

            ResetTeamToolRuntimeAuthoritative();

            var inv = GetComponent<PlayerInventory>();
            if (inv != null
                && inv.TeamToolSlot != null)
            {
                inv.TryRemove(
                    inv.TeamToolSlot);
            }
            return true;
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestHelpPing(uint sequence, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester)
                || ValidateRequester(requester, sequence, requireActivePlayer: false) != InteractionValidationResult.Accepted)
            {
                return;
            }

            var lifeState = GetComponent<NetworkPlayerLifeState>();
            if (lifeState != null && lifeState.IsDowned
                && HelpPingCooldown.ExpiredOrNotRunning(Runner))
            {
                HelpPingOrdinal++;
                MatchAuthorityRuntime.Instance?.RecordHelpPingUsed(
                    requester,
                    $"player:{Object.Id}:help-ping:{HelpPingOrdinal}",
                    transform.position);
                HelpPingCooldown = TickTimer.CreateFromSeconds(Runner, 3f);
            }

            if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;
        }

        private static string ToolTypeFor(int toolId)
        {
            switch (toolId)
            {
                case 1: return "FIELD_SCANNER";
                case 2: return "NOISE_MAKER";
                case 3: return "FIRST_AID_KIT";
                case 4: return "DOOR_JAMMER";
                case 6: return "CORE_STABILIZER";
                default: return null;
            }
        }

        public bool IsCoreStabilizerActive
        {
            get
            {
                var state = GetComponent<LobbyPlayerState>();

                return Runner != null
                    && Runner.IsRunning
                    && state != null
                    && state.IsGameplayPlayer
                    && state.ToolId == LobbyPlayerState.CoreStabilizerToolId
                    && !CoreStabilizerActiveTimer.ExpiredOrNotRunning(Runner);
            }
        }

        public long V02StabilizerUntilTick => IsCoreStabilizerActive
            ? (long)Runner.Tick.Raw + (CoreStabilizerActiveTimer.RemainingTicks(Runner) ?? 0) : 0;
        public uint V02StabilizerActivationOrdinal => IsCoreStabilizerActive ? TeamToolOrdinal : 0;

        public bool IsCoreStabilizerCovering(Vector3 worldPosition)
        {
            if (!IsCoreStabilizerActive)
            {
                return false;
            }

            float radius = CoreStabilizerRules.SupportRadius;
            return (worldPosition - transform.position).sqrMagnitude
                <= radius * radius;
        }

        public float GetCoreStabilizerCooldownRemaining()
        {
            if (IsDebugGodModeActive)
            {
                return 0f;
            }

            if (Runner != null
                && Runner.IsRunning)
            {
                return TeamToolCooldown
                    .RemainingTime(Runner)
                    ?? 0f;
            }

            return Mathf.Max(
                0f,
                _offlineCoreStabilizerCooldownUntil
                - Time.time);
        }

        private bool IsDebugGodModeActive =>
            GetComponent<NetworkPlayerLifeState>()?.DebugGodModeBypassesToolRules == true;

        private void SetTeamToolCooldown(float seconds)
        {
            if (IsDebugGodModeActive)
            {
                TeamToolCooldown = TickTimer.None;
                return;
            }

            TeamToolCooldown =
                TickTimer.CreateFromSeconds(
                    Runner,
                    seconds);
        }

        private void ResetTeamToolRuntimeAuthoritative()
        {
            ResetTeamToolRuntimeAuthoritative(false);
        }

        private void ResetTeamToolRuntimeAuthoritative(
            bool preserveCooldown = false)
        {
            if (!preserveCooldown)
            {
                TeamToolCooldown =
                    TickTimer.None;
            }

            CoreStabilizerActiveTimer =
                TickTimer.None;

            ClearStabilizerBuffedPlayers();
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void RpcPlayCoreStabilizerFeedback(Vector3 position, NetworkBool stabilizedAny)
        {
            if (_coreStabilizerPulseClip != null)
            {
                EchoProtocol.Audio.GameAudioRuntime.AtPoint(_coreStabilizerPulseClip, position, .45f);
            }
        }

        private void UpdateCoreStabilizerAuthoritative()
        {
            var state = GetComponent<LobbyPlayerState>();

            bool hasStabilizer =
                state != null
                && state.IsGameplayPlayer
                && state.ToolId
                    == LobbyPlayerState.CoreStabilizerToolId
                && !CoreStabilizerActiveTimer
                    .ExpiredOrNotRunning(Runner);

            if (!hasStabilizer)
            {
                ClearStabilizerBuffedPlayers();
                return;
            }

            var currentBuffedPlayers =
                new HashSet<LobbyPlayerState>();

            float supportRadiusSqr =
                CoreStabilizerRules.SupportRadius
                * CoreStabilizerRules.SupportRadius;

            foreach (var player in Runner.ActivePlayers)
            {
                if (!Runner.TryGetPlayerObject(
                        player,
                        out var playerObject)
                    || playerObject == null
                    || !playerObject.IsValid)
                {
                    continue;
                }

                if (!playerObject.TryGetComponent<
                        LobbyPlayerState>(
                        out var playerState)
                    || !playerState.IsGameplayPlayer
                    || playerState.Disconnected)
                {
                    continue;
                }

                if (!playerObject.TryGetComponent<
                        NetworkPlayerLifeState>(
                        out var lifeState)
                    || lifeState.Status
                        != NetworkPlayerLifeStatus.Alive)
                {
                    continue;
                }

                Vector3 delta =
                    playerObject.transform.position
                    - transform.position;

                if (delta.sqrMagnitude
                    > supportRadiusSqr)
                {
                    continue;
                }

                currentBuffedPlayers.Add(
                    playerState);

                playerState
                    .SetStabilizerBuffedAuthoritative(
                        true);
            }

            for (int i = _stabilizerBuffedPlayers.Count - 1; i >= 0; i--)
            {
                var player =
                    _stabilizerBuffedPlayers[i];

                if (player == null
                    || !currentBuffedPlayers.Contains(
                        player))
                {
                    if (player != null
                        && player.Object != null
                        && player.Object.IsValid)
                    {
                        player
                            .SetStabilizerBuffedAuthoritative(
                                false);
                    }

                    _stabilizerBuffedPlayers
                        .RemoveAt(i);
                }
            }

            foreach (var player
                     in currentBuffedPlayers)
            {
                if (!_stabilizerBuffedPlayers
                        .Contains(player))
                {
                    _stabilizerBuffedPlayers
                        .Add(player);
                }
            }
        }

        private void ClearStabilizerBuffedPlayers()
        {
            if (_stabilizerBuffedPlayers == null || _stabilizerBuffedPlayers.Count == 0)
            {
                return;
            }

            for (int i = 0; i < _stabilizerBuffedPlayers.Count; i++)
            {
                var player = _stabilizerBuffedPlayers[i];
                if (player != null
                    && player.Object != null
                    && player.Object.IsValid)
                {
                    player.SetStabilizerBuffedAuthoritative(false);
                }
            }

            _stabilizerBuffedPlayers.Clear();
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestInteraction(NetworkId targetId, uint sequence, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester))
            {
                Debug.LogWarning(
                    $"[Interaction] Rejected request from {info.Source}; owner is {Object.InputAuthority}.");
                return;
            }

            var result = ValidateRequester(requester, sequence);
            NetworkInteractable target = null;

            if (result == InteractionValidationResult.Accepted &&
                (!Runner.TryFindObject(targetId, out var targetObject) ||
                 !targetObject.TryGetComponent(out target)))
            {
                result = InteractionValidationResult.InvalidTarget;
            }

            if (result == InteractionValidationResult.Accepted)
            {
                var context = new InteractionContext(this, target, requester);
                result = target.ValidateInteraction(context);
                if (result == InteractionValidationResult.Accepted)
                {
                    target.ExecuteAuthoritative(context);
                    if (target.EmitsRuntimeInteractionNoise)
                    {
                        HostRuntimeNoiseService.EnsureExists(MatchAuthorityRuntime.Instance)
                            .TryAccept(
                                requester,
                                target.RuntimeInteractionNoiseType,
                                RuntimeNoiseSourceOccurrenceKey.ForInteraction(
                                    Object.Id.ToString(),
                                    sequence),
                                target.RuntimeInteractionNoiseOrigin,
                                out _);
                    }
                }
            }

            // Consume every new sequence, including rejected commands, so it cannot be replayed later.
            if (sequence > LastProcessedSequence) LastProcessedSequence = sequence;

            RuntimeLog.Log(
                RuntimeLogCategory.Interaction,
                $"[Interaction] Requester={requester}, target={targetId}, sequence={sequence}, result={result}.");
            RpcInteractionResult(requester, targetId, sequence, (int)result);
        }

        private bool TryResolveRequester(PlayerRef source, out PlayerRef requester)
        {
            return RpcRequesterResolver.TryResolveEffectiveRequester(
                source,
                Object.InputAuthority,
                Object.HasStateAuthority,
                Object.HasInputAuthority,
                out requester);
        }

        private InteractionValidationResult ValidateRequester(PlayerRef source, uint sequence, bool requireActivePlayer = true)
        {
            if (EchoProtocol.Cinematics.OpeningCutsceneCoordinator.IsGameplayBlocked)
                return InteractionValidationResult.InvalidRequester;
            if (NetworkPlayerFlashlight.IsResonating(gameObject)) return InteractionValidationResult.InvalidRequester;
            if (!Object.HasStateAuthority || !source.IsValid || source != Object.InputAuthority)
            {
                return InteractionValidationResult.InvalidRequester;
            }
            if (!Runner.TryGetPlayerObject(source, out var ownedPlayer) || ownedPlayer != Object)
            {
                return InteractionValidationResult.InvalidRequester;
            }

            var playerState = GetComponent<LobbyPlayerState>();
            if (playerState == null || !playerState.IsGameplayPlayer)
            {
                return InteractionValidationResult.InvalidRequester;
            }
            var lifeState = GetComponent<NetworkPlayerLifeState>();
            if ((requireActivePlayer && (lifeState == null || !lifeState.CanInitiateAction))
                || NetworkMatchState.Instance != null && NetworkMatchState.Instance.IsEnded)
            {
                return InteractionValidationResult.InvalidRequester;
            }

            return sequence == 0 || sequence <= LastProcessedSequence
                ? InteractionValidationResult.DuplicateRequest
                : InteractionValidationResult.Accepted;
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
        private void RpcInteractionResult(
            [RpcTarget] PlayerRef targetPlayer,
            NetworkId targetId,
            uint sequence,
            int result)
        {
            CompleteLocally(targetId, sequence, (InteractionValidationResult)result);
        }

        private uint NextSequence()
        {
            // The networked watermark survives migration; the local counter does not.
            // Rebase before every RPC so a newly restored interactor never replays IDs.
            if (_nextSequence < LastProcessedSequence)
            {
                RuntimeLog.Log(
                    RuntimeLogCategory.Interaction,
                    $"NPI_SEQUENCE_RESYNC|object={Object.Id}|localBefore={_nextSequence}|networkedWatermark={LastProcessedSequence}");
                _nextSequence = LastProcessedSequence;
            }
            _nextSequence++;
            if (_nextSequence == 0) _nextSequence = 1;
            return _nextSequence;
        }

        private static void CompleteLocally(
            NetworkId targetId,
            uint sequence,
            InteractionValidationResult result)
        {
            LocalRequestCompleted?.Invoke(new InteractionRequestResult(targetId, sequence, result));
        }
    }
}
