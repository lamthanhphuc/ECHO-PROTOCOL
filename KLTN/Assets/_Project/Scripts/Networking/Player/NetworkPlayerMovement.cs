using EchoProtocol.AI.Listener.Noise;
using EchoProtocol.Diagnostics;
using EchoProtocol.Settings;
using Fusion;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using EchoProtocol.Networking.Authority;

namespace EchoProtocol.Networking
{
    public struct NetworkPlayerInput : INetworkInput
    {
        public Vector2 Move;
        public float LookYaw;
        public float LookPitch;
        public NetworkBool JumpPressed;
        public NetworkBool SprintHeld;
        public NetworkBool CrouchHeld;
        public NetworkBool ResonanceHeld;
    }

    [RequireComponent(typeof(NetworkCharacterController))]
    public sealed class NetworkPlayerMovement : NetworkBehaviour,
        IInputAuthorityGained,
        IInputAuthorityLost
    {
        [SerializeField] private InputActionAsset _inputActions;
        [SerializeField, Min(0f)] private float _walkSpeed = 4f;
        [SerializeField, Min(0f)] private float _sprintSpeed = 7f;
        [SerializeField] private bool _allowJump = false;
        [SerializeField, Min(1f)] private float _maxStamina = 100f;
        [SerializeField, Min(0f)] private float _sprintStaminaDrainPerSecond = 25f;
        [SerializeField, Min(0f)] private float _staminaRegenPerSecond = 18f;
        [SerializeField, Min(0f)] private float _minStaminaToSprint = 5f;

        private float EffectiveWalkSpeed =>
            Object != null && Object.IsValid && RemoteFixedWalkSpeed > 0f
                ? RemoteFixedWalkSpeed : _walkSpeed;

        private float EffectiveSprintSpeed =>
            Object != null && Object.IsValid && RemoteFixedSprintSpeed > 0f
                ? RemoteFixedSprintSpeed : _sprintSpeed;

        public bool HasRemoteFixedBalance =>
            Object != null
            && Object.IsValid
            && RemoteFixedWalkSpeed > 0f
            && RemoteFixedSprintSpeed > 0f
            && RemoteFixedMaxStamina > 0f;

        public bool MatchesRemoteFixedBalance(
            RemoteFixedBalanceSnapshot snapshot) =>
            snapshot != null
            && HasRemoteFixedBalance
            && Mathf.Approximately(
                RemoteFixedWalkSpeed, snapshot.player.walkSpeed)
            && Mathf.Approximately(
                RemoteFixedSprintSpeed, snapshot.player.sprintSpeed)
            && Mathf.Approximately(
                RemoteFixedMaxStamina, snapshot.player.maxStamina)
            && Mathf.Approximately(RemoteFixedStaminaDrain, snapshot.Get("staminaDrain", 0f))
            && Mathf.Approximately(RemoteFixedStaminaRecovery, snapshot.Get("staminaRecovery", 0f));

        [Networked] private float RemoteFixedStaminaDrain { get; set; }
        [Networked] private float RemoteFixedStaminaRecovery { get; set; }

        private float StaminaResumeThreshold =>
            Mathf.Max(
                _minStaminaToSprint,
                (EchoProtocol.Salvage.SalvageSite.IsActive ? BaseMaxStamina : MaxStamina) * 0.3f);

        private NetworkCharacterController _controller;
        private CharacterController _unityCharacterController;
        private InputAction _moveAction;
        private InputAction _jumpAction;
        private InputAction _sprintAction;
        private InputAction _crouchAction;
        private PlayerCamera _playerCamera;
        private float? _pendingGameplaySpawnYaw;
        private PlayerUpperBodyAim _upperBodyAim;
        private NetworkBootstrap _bootstrap;
        private bool _isSceneLoadDoneSubscribed;
        private bool _localInputInitialized;
        private TickTimer _nextMovementNoise;
        private RuntimeNoiseType _lastMovementNoiseType;
        private bool _hasLastMovementNoiseType;
        private bool _lastCoreCarryWasStabilized;
        private Vector3 _offlineVelocity;
        private Vector2 _offlineAnimationMoveInput;
        private bool _offlineAnimationSprinting;
        private bool _offlineAnimationCrouching;
        private bool _offlineAnimationPushing;
        private float _offlineCurrentStamina;
        private bool _offlineStaminaExhausted;

        [SerializeField, Min(0f)] private float _standingHeight = 2f;
        [SerializeField, Min(0f)] private float _crouchHeight = 1.2f;
        [SerializeField, Min(0f)] private float _downedHeight = 0.75f;
        [SerializeField, Min(0f)] private float _crouchTransitionSpeed = 10f;

        [Networked] private float RemoteFixedWalkSpeed { get; set; }
        [Networked] private float RemoteFixedSprintSpeed { get; set; }
        [Networked] private float RemoteFixedMaxStamina { get; set; }
        [Networked] private float NetworkCurrentStamina { get; set; }
        [Networked] private NetworkBool StaminaExhausted { get; set; }
        [Networked] private float LookPitch { get; set; }
        [Networked] private float AnimationMoveX { get; set; }
        [Networked] private float AnimationMoveY { get; set; }
        [Networked] private NetworkBool AnimationSprintHeld { get; set; }
        [Networked] private NetworkBool AnimationPushHeld { get; set; }
        [Networked] public NetworkBool IsHidden { get; set; }
        [Networked] public ulong CurrentHideSpotId { get; set; }
        [Networked] public NetworkString<_32> AEDV02HideTokenId { get; set; }
        [Networked] public ulong AEDV02ProtectedHideSpotId { get; set; }
        [Networked] public TickTimer AEDV02HideProtectionTimer { get; set; }
        [Networked] public TickTimer AEDV02HideGraceTimer { get; set; }
        [Networked] public int AEDV02HidePlanRevision { get; set; }
        [Networked] public int AEDV02HideGrantsUsed { get; set; }
        [Networked] public NetworkBool IsCrouching { get; set; }
        [Networked] private TickTimer ExternalSlowTimer { get; set; }
        [Networked] private float ExternalSlowMultiplier { get; set; }
        [Networked] private TickTimer ExternalKnockbackTimer { get; set; }
        [Networked] private Vector3 ExternalKnockbackDirection { get; set; }
        [Networked] private float ExternalKnockbackSpeed { get; set; }
        [Networked] private TickTimer Zone2InterruptTimer { get; set; }

        public bool IsZone2InteractionDisrupted => Runner != null
            && Zone2InterruptTimer.IsRunning && !Zone2InterruptTimer.Expired(Runner);

        public float CurrentPitch => LookPitch;
        public long V02SlowUntilTick => Object != null && Object.IsValid && Runner != null && ExternalSlowTimer.IsRunning
            ? Runner.Tick.Raw + System.Math.Max(0, ExternalSlowTimer.RemainingTicks(Runner) ?? 0) : 0;
        private bool UsesPurgeStamina => SceneManager.GetActiveScene().name == AlienHuntMission.SceneName;
        public const float PurgeDefaultMaxStamina = 250f;
        public float MaxStamina => BaseMaxStamina + EchoProtocol.Salvage.SalvageRunState.PowerBonus(gameObject, EchoProtocol.Salvage.SalvagePower.Stamina);
        private float BaseMaxStamina => Object != null && Object.IsValid && RemoteFixedMaxStamina > 0f
            ? RemoteFixedMaxStamina
            : UsesPurgeStamina ? PurgeDefaultMaxStamina : _maxStamina;
        private float SprintStaminaDrain => HasRemoteFixedBalance && RemoteFixedStaminaDrain > 0f
            ? RemoteFixedStaminaDrain : UsesPurgeStamina ? 22f : _sprintStaminaDrainPerSecond;
        private float StaminaRegen => BaseStaminaRegen * EchoProtocol.Salvage.SalvageRunState.PowerMultiplier(gameObject, EchoProtocol.Salvage.SalvagePower.Recovery);
        private float BaseStaminaRegen => HasRemoteFixedBalance && RemoteFixedStaminaRecovery > 0f
            ? RemoteFixedStaminaRecovery : UsesPurgeStamina ? 50f : _staminaRegenPerSecond;
        public bool IsPresentationGrounded => Runner != null && Object != null && Object.IsValid
            ? _controller != null && _controller.Grounded
            : _unityCharacterController != null && _unityCharacterController.isGrounded;

        public float CurrentStamina
        {
            get
            {
                if (Runner == null || Object == null || !Object.IsValid)
                {
                    return _offlineCurrentStamina;
                }

                return NetworkCurrentStamina;
            }
        }

        public Vector2 AnimationMoveInput
        {
            get
            {
                if (Runner == null || Object == null || !Object.IsValid)
                {
                    return _offlineAnimationMoveInput;
                }

                return new Vector2(AnimationMoveX, AnimationMoveY);
            }
        }

        public bool IsAnimationSprinting
        {
            get
            {
                if (Runner == null || Object == null || !Object.IsValid)
                {
                    return _offlineAnimationSprinting;
                }

                return AnimationSprintHeld;
            }
        }

        public bool IsAnimationCrouching
        {
            get
            {
                if (Runner == null || Object == null || !Object.IsValid)
                {
                    return _offlineAnimationCrouching;
                }

                return IsCrouching;
            }
        }

        public bool IsAnimationPushing
        {
            get
            {
                if (Runner == null || Object == null || !Object.IsValid)
                {
                    return _offlineAnimationPushing;
                }

                return AnimationPushHeld;
            }
        }

        public void SetAnimationPushing(bool active)
        {
            if (Runner == null || Object == null || !Object.IsValid)
            {
                _offlineAnimationPushing = active;
                return;
            }

            if (Object.HasStateAuthority)
            {
                AnimationPushHeld = active;
                return;
            }

            if (Object.HasInputAuthority)
            {
                RpcSetAnimationPushing(active);
            }
        }

        public bool CanSprintInDirection(Vector2 moveInput)
        {
            // Backward movement (pressing S, moveInput.y < -0.01f) does not allow sprint and stays at normal walk speed
            return moveInput.y >= -0.01f;
        }

        public bool TryApplySlowAuthoritative(float multiplier, float durationSeconds)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority
                || durationSeconds <= 0f || multiplier <= 0f || multiplier >= 1f)
            {
                return false;
            }

            ExternalSlowMultiplier = Mathf.Clamp(multiplier, 0.1f, 1f);
            ExternalSlowTimer = TickTimer.CreateFromSeconds(Runner, durationSeconds);
            return true;
        }

        public bool TryApplyKnockbackAuthoritative(Vector3 direction, float speed, float durationSeconds)
        {
            direction = Vector3.ProjectOnPlane(direction, Vector3.up);
            if (direction.sqrMagnitude < 0.001f) direction = transform.forward;
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority
                || speed <= 0f || durationSeconds <= 0f)
                return false;

            ExternalKnockbackDirection = direction.normalized;
            ExternalKnockbackSpeed = speed;
            ExternalKnockbackTimer = TickTimer.CreateFromSeconds(Runner, durationSeconds);
            Vector3 motion = ExternalKnockbackDirection * speed * durationSeconds;
            motion = FloodedWaterBoundary.ConstrainMotion(_unityCharacterController, motion);
            _unityCharacterController.Move(motion);
            _controller.Teleport(transform.position, transform.rotation);
            Physics.SyncTransforms();
            return true;
        }

        private bool TickExternalKnockback()
        {
            if (!ExternalKnockbackTimer.IsRunning) return false;
            if (ExternalKnockbackTimer.Expired(Runner))
            {
                ExternalKnockbackTimer = TickTimer.None;
                return false;
            }

            return true;
        }

        public void InterruptZone2InteractionAuthoritative(float durationSeconds)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority
                || !Object.InputAuthority.IsRealPlayer || durationSeconds <= 0f) return;
            Zone2InterruptTimer = TickTimer.CreateFromSeconds(Runner, durationSeconds);
            RpcInterruptZone2Interaction(Object.InputAuthority);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
        private void RpcInterruptZone2Interaction([RpcTarget] PlayerRef target)
        {
            EchoProtocol.MatchFlow.Zone2MinigameUIFocus.CloseOthers(null);
        }

        private float GetExternalSlowMultiplier()
        {
            if (!ExternalSlowTimer.IsRunning) return 1f;
            if (ExternalSlowTimer.Expired(Runner))
            {
                if (Object.HasStateAuthority)
                {
                    ExternalSlowTimer = TickTimer.None;
                    ExternalSlowMultiplier = 1f;
                }
                return 1f;
            }
            return Mathf.Clamp(ExternalSlowMultiplier, 0.1f, 1f);
        }

        private void Awake()
        {
            EchoProtocol.Audio.GameAudioRuntime.RegisterEmitter(this);
            _controller = GetComponent<NetworkCharacterController>();
            _unityCharacterController = GetComponent<CharacterController>();
            _offlineCurrentStamina = MaxStamina;
            ApplyCharacterControllerDimensions(_standingHeight, immediate: true);

            if (_inputActions != null)
            {
                var playerMap = _inputActions.FindActionMap("Player", false);
                _moveAction = playerMap?.FindAction("Move", false);
                _jumpAction = playerMap?.FindAction("Jump", false);
                _sprintAction = playerMap?.FindAction("Sprint", false);
                _crouchAction = playerMap?.FindAction("Crouch", false);
            }

            if (_moveAction == null)
            {
                _moveAction = new InputAction("Move", InputActionType.Value);
                _moveAction.AddCompositeBinding("2DVector")
                    .With("Up", "<Keyboard>/w")
                    .With("Down", "<Keyboard>/s")
                    .With("Left", "<Keyboard>/a")
                    .With("Right", "<Keyboard>/d");
            }
            if (_jumpAction == null)
            {
                _jumpAction = new InputAction("Jump", InputActionType.Button, "<Keyboard>/space");
            }
            if (_sprintAction == null)
            {
                _sprintAction = new InputAction("Sprint", InputActionType.Button, "<Keyboard>/leftShift");
            }
            if (_crouchAction == null)
            {
                _crouchAction = new InputAction("Crouch", InputActionType.Button, "<Keyboard>/c");
            }
            GameplayInputSettings.RegisterAction(_moveAction);
            GameplayInputSettings.RegisterAction(_sprintAction);
            GameplayInputSettings.RegisterAction(_crouchAction);
        }

        private void OnDestroy()
        {
            GameplayInputSettings.UnregisterAction(_moveAction);
            GameplayInputSettings.UnregisterAction(_sprintAction);
            GameplayInputSettings.UnregisterAction(_crouchAction);
        }

        private void Start()
        {
            if (Runner == null || Object == null || !Object.IsValid)
            {
                _moveAction?.Enable();
                _jumpAction?.Enable();
                _sprintAction?.Enable();
                _crouchAction?.Enable();
                BindLocalPlayerCameraIfNeeded();
            }
        }

        private void Update()
        {
            if (Runner == null || Object == null || !Object.IsValid)
            {
                HandleOfflineMovement();
            }
        }

        private void HandleOfflineMovement()
        {
            if (_unityCharacterController == null)
            {
                _unityCharacterController = GetComponent<CharacterController>();
                if (_unityCharacterController == null) return;
            }

            if (_playerCamera == null)
            {
                BindLocalPlayerCameraIfNeeded();
            }

            bool blocked = PlayerInteractionControlLock.IsGameplayInputBlocked(gameObject);
            Vector2 moveInput = blocked ? Vector2.zero : _moveAction?.ReadValue<Vector2>() ?? Vector2.zero;
            bool sprintHeld = !blocked && (_sprintAction?.IsPressed() ?? false);
            bool jumpPressed = !blocked && (_jumpAction?.WasPressedThisFrame() ?? false);
            bool isCarryingCoreOffline = IsCarryingCore();
            bool allowsCrouchOffline = CoreStabilizerRules.AllowsCrouch(
                isCarryingCoreOffline, IsHoldingCoreStabilizer());
            if (!blocked) _offlineAnimationCrouching = allowsCrouchOffline && IsCrouchPressed();

            Vector3 localDirection = new Vector3(moveInput.x, 0f, moveInput.y);
            if (localDirection.sqrMagnitude > 1f)
            {
                localDirection.Normalize();
            }

            bool isSprintMoving =
                !isCarryingCoreOffline
                && !_offlineAnimationCrouching
                && !_offlineStaminaExhausted
                && sprintHeld
                && _offlineCurrentStamina
                    > _minStaminaToSprint
                && CanSprintInDirection(
                    moveInput)
                && localDirection.sqrMagnitude
                    > 0.01f;

            UpdateStaminaOffline(
                isSprintMoving);

            if (_offlineStaminaExhausted)
            {
                isSprintMoving = false;
            }

            float speed =
                _offlineAnimationCrouching
                ? EffectiveWalkSpeed * 0.55f
                    : isSprintMoving
                    ? EffectiveSprintSpeed
                    : EffectiveWalkSpeed;

            _offlineAnimationMoveInput =
                new Vector2(
                    localDirection.x,
                    localDirection.z);

            _offlineAnimationSprinting =
                isSprintMoving;

            var offlineLifeState = GetComponent<NetworkPlayerLifeState>();
            bool isOfflineDowned = offlineLifeState != null && offlineLifeState.IsDowned;
            ApplyCharacterControllerDimensions(
                isOfflineDowned ? _downedHeight : _offlineAnimationCrouching ? _crouchHeight : _standingHeight,
                immediate: false);

            float yaw = _playerCamera != null ? _playerCamera.Yaw : transform.eulerAngles.y;
            Quaternion lookRotation = Quaternion.Euler(0f, yaw, 0f);
            transform.rotation = lookRotation;

            Vector3 worldDirection = lookRotation * localDirection * speed;

            if (_unityCharacterController.isGrounded)
            {
                _offlineVelocity.y = -2f;
                if (_allowJump && jumpPressed)
                {
                    _offlineVelocity.y = 5f;
                }
            }
            else
            {
                _offlineVelocity.y += -9.81f * Time.deltaTime;
            }

            Vector3 finalMotion = (worldDirection + Vector3.up * _offlineVelocity.y) * Time.deltaTime;
            finalMotion = FloodedWaterBoundary.ConstrainMotion(_unityCharacterController, finalMotion);
            _unityCharacterController.Move(finalMotion);

        }

        public void ApplyRemoteFixedBalanceAuthoritative(
            RemoteFixedBalanceSnapshot snapshot)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority)
                return;

            RemoteFixedWalkSpeed = snapshot != null ? snapshot.player.walkSpeed : 0f;
            RemoteFixedSprintSpeed = snapshot != null ? snapshot.player.sprintSpeed : 0f;
            RemoteFixedMaxStamina = snapshot != null ? snapshot.player.maxStamina : 0f;
            RemoteFixedStaminaDrain = snapshot?.Get("staminaDrain", 0f) ?? 0f;
            RemoteFixedStaminaRecovery = snapshot?.Get("staminaRecovery", 0f) ?? 0f;
            NetworkCurrentStamina = MaxStamina;
            StaminaExhausted = false;

            if (snapshot != null)
            {
                Debug.Log(
                    $"[RemoteFixed] Player movement applied: walk={EffectiveWalkSpeed}, " +
                    $"sprint={EffectiveSprintSpeed}, stamina={MaxStamina}");
            }
        }

        public override void Spawned()
        {
            bool migrationResume =
                NetworkBootstrap.IsHostMigrationResumeActive;

            if (Object.HasStateAuthority)
            {
                if (!migrationResume)
                {
                    IsHidden = false;
                    CurrentHideSpotId = 0UL;
                    AEDV02HideTokenId = default;
                    AEDV02ProtectedHideSpotId = 0;
                    AEDV02HideProtectionTimer = TickTimer.None;
                    AEDV02HideGraceTimer = TickTimer.None;
                    AEDV02HidePlanRevision = 0;
                    AEDV02HideGrantsUsed = 0;

                    NetworkCurrentStamina =
                        MaxStamina;

                    StaminaExhausted =
                        false;

                    ExternalSlowTimer =
                        TickTimer.None;

                    ExternalSlowMultiplier =
                        1f;
                }
                else
                {
                    RestoreMigratedHidingAuthority();
                }
            }

            if (Object.HasInputAuthority)
            {
                ActivateLocalInput(
                    preserveReplicatedState: migrationResume);
            }
        }

        public void InputAuthorityGained()
        {
            // Spawned is not invoked again when a restored/reconnected
            // PlayerObject receives InputAuthority after its initial spawn.
            ActivateLocalInput(
                preserveReplicatedState: true);
        }

        public void InputAuthorityLost()
        {
            DeactivateLocalInput();
        }

        private void ActivateLocalInput(
            bool preserveReplicatedState)
        {
            if (Object == null
                || !Object.IsValid
                || !Object.HasInputAuthority)
            {
                return;
            }

            var hiding =
                GetComponent<PlayerHidingController>();

            if (!_localInputInitialized
                && preserveReplicatedState)
            {
                RestoreMigratedLocalHiding(hiding);
            }
            else if (!_localInputInitialized
                     && hiding != null
                     && hiding.IsHidden)
            {
                hiding.ExitHiding();
            }

            _bootstrap = NetworkBootstrap.Instance;
            if (_bootstrap != null && !_isSceneLoadDoneSubscribed)
            {
                _bootstrap.NetworkSceneLoadDone += HandleNetworkSceneLoadDone;
                _isSceneLoadDoneSubscribed = true;
            }

            BindLocalPlayerCameraIfNeeded();

            _moveAction?.Enable();
            _jumpAction?.Enable();
            _sprintAction?.Enable();
            _crouchAction?.Enable();

            if (_bootstrap == null
                || !_bootstrap.RegisterLocalInputProvider(
                    Object,
                    ReadLocalInput))
            {
                _moveAction?.Disable();
                _jumpAction?.Disable();
                _sprintAction?.Disable();
                _crouchAction?.Disable();
                return;
            }

            var firstInitialization =
                !_localInputInitialized;

            _localInputInitialized = true;

            if (!firstInitialization)
            {
                return;
            }

            RuntimeLog.Log(
                RuntimeLogCategory.PlayerMovement,
                $"[NetworkMovement] Local input provider registered for {Object.InputAuthority}.");
        }

        private void DeactivateLocalInput()
        {
            if (_bootstrap != null
                && _isSceneLoadDoneSubscribed)
            {
                _bootstrap.NetworkSceneLoadDone -=
                    HandleNetworkSceneLoadDone;

                _isSceneLoadDoneSubscribed = false;
            }

            _bootstrap?.UnregisterLocalInputProvider(
                Object);

            _moveAction?.Disable();
            _jumpAction?.Disable();
            _sprintAction?.Disable();
            _crouchAction?.Disable();
            _playerCamera = null;
            _localInputInitialized = false;
        }

        private void RestoreMigratedHidingAuthority()
        {
            if (!IsHidden || CurrentHideSpotId == 0UL)
            {
                return;
            }

            if (!global::HidingSpot.TryResolveByStableId(
                    CurrentHideSpotId,
                    out var spot))
            {
                Debug.LogWarning(
                    $"[NetworkMovement] Could not resolve migrated hiding spot {CurrentHideSpotId} for {Object.InputAuthority}.");
                return;
            }

            if (!global::HidingSpot.TryReserveNetworkSpot(
                    Runner,
                    CurrentHideSpotId,
                    Object.InputAuthority))
            {
                Debug.LogWarning(
                    $"[NetworkMovement] Could not rebuild migrated hiding reservation spot={CurrentHideSpotId}, player={Object.InputAuthority}.");
                return;
            }

            var hiding =
                GetComponent<PlayerHidingController>();

            if (hiding != null
                && !hiding.RestoreMigratedHiding(
                    spot,
                    false))
            {
                Debug.LogWarning(
                    $"[NetworkMovement] Could not rebuild Host hiding occupant spot={CurrentHideSpotId}, player={Object.InputAuthority}.");
            }
        }

        private void RestoreMigratedLocalHiding(
            PlayerHidingController hiding)
        {
            if (!IsHidden || CurrentHideSpotId == 0UL)
            {
                return;
            }

            if (hiding == null)
            {
                Debug.LogWarning(
                    $"[NetworkMovement] Local migrated hidden player {Object.InputAuthority} has no PlayerHidingController.");
                return;
            }

            if (!global::HidingSpot.TryResolveByStableId(
                    CurrentHideSpotId,
                    out var spot))
            {
                Debug.LogWarning(
                    $"[NetworkMovement] Local migrated hiding spot {CurrentHideSpotId} could not be resolved.");
                return;
            }

            if (!hiding.RestoreMigratedHiding(
                    spot,
                    true))
            {
                Debug.LogWarning(
                    $"[NetworkMovement] Local hiding presentation could not be restored for spot={CurrentHideSpotId}.");
            }
        }

        public override void Despawned(NetworkRunner runner, bool hasState)
        {
            if (runner != null
                && Object != null
                && Object.InputAuthority.IsRealPlayer)
            {
                global::HidingSpot.ReleaseAllNetworkSpots(
                    runner,
                    Object.InputAuthority);
            }

            DeactivateLocalInput();
        }

        private float _nextMovementDiagnosticAt;

        private void TraceMovementBlock(string reason)
        {
            if (!Debug.isDebugBuild || !Object.HasInputAuthority || !Object.HasStateAuthority ||
                Time.unscaledTime < _nextMovementDiagnosticAt) return;
            var keyboard = UnityEngine.InputSystem.Keyboard.current;
            if (keyboard == null || !(keyboard.wKey.isPressed || keyboard.aKey.isPressed ||
                keyboard.sKey.isPressed || keyboard.dKey.isPressed || keyboard.spaceKey.isPressed)) return;

            _nextMovementDiagnosticAt = Time.unscaledTime + 2f;
            Debug.LogWarning($"[MovementRecovery] reason={reason} tick={Runner.Tick} position={transform.position}");
        }

        public override void FixedUpdateNetwork()
        {
            if (NetworkBootstrap.IsHostMigrationReconciliationPending)
                return;

            if (EchoProtocol.Cinematics.OpeningCutsceneCoordinator.IsGameplayBlocked)
            {
                AnimationMoveX = AnimationMoveY = 0f;
                AnimationSprintHeld = AnimationPushHeld = false;
                return;
            }

            var lobbyState = GetComponent<LobbyPlayerState>();
            if (lobbyState != null && lobbyState.Object != null && lobbyState.Object.IsValid)
            {
                if (!lobbyState.IsGameplayPlayer && !LobbyMapCatalog.IsGameplayScene(SceneManager.GetActiveScene().name))
                {
                    return;
                }
            }

            if (TickExternalKnockback())
            {
                AnimationMoveX = AnimationMoveY = 0f;
                AnimationSprintHeld = false;
                AnimationPushHeld = false;
                return;
            }

            var lifeState = GetComponent<NetworkPlayerLifeState>();

            if (lifeState != null && !lifeState.CanMove)
            {
                TraceMovementBlock($"life-state-{lifeState.Status}");
                AnimationMoveX = AnimationMoveY = 0f;
                AnimationSprintHeld = false;
                AnimationPushHeld = false;
                UpdateStaminaAuthoritative(false);
                return;
            }

            var hidingController = GetComponent<PlayerHidingController>();
            if (IsHidden || (hidingController != null && hidingController.IsHidden))
            {
                TraceMovementBlock("hiding");
                AnimationMoveX = 0f;
                AnimationMoveY = 0f;
                AnimationSprintHeld = false;
                AnimationPushHeld = false;
                UpdateStaminaAuthoritative(false);
                return;
            }

            if (!GetInput(out NetworkPlayerInput input))
            {
                TraceMovementBlock("missing-network-input");
                UpdateStaminaAuthoritative(false);
                return;
            }

            if (input.Move.sqrMagnitude == 0f) TraceMovementBlock("empty-movement-input");
            var localDirection = new Vector3(input.Move.x, 0f, input.Move.y);
            if (localDirection.sqrMagnitude > 1f)
            {
                localDirection.Normalize();
            }
            AnimationMoveX = localDirection.x;
            AnimationMoveY = localDirection.z;

            var lookRotation = Quaternion.Euler(0f, input.LookYaw, 0f);
            var direction = lookRotation * localDirection;

            bool isCarryingCore = lobbyState != null && lobbyState.Object != null && lobbyState.Object.IsValid && lobbyState.CarriedCoreId.IsValid;
            bool canInitiateAction = lifeState == null || lifeState.CanInitiateAction;
            bool wantsCrouch = input.CrouchHeld
                && canInitiateAction
                && (NetworkPlayerFlashlight.IsResonating(gameObject) || CoreStabilizerRules.AllowsCrouch(isCarryingCore,
                    lobbyState != null && lobbyState.ToolId == LobbyPlayerState.CoreStabilizerToolId));
            if (Object.HasStateAuthority)
            {
                IsCrouching = wantsCrouch;
            }

            bool effectiveCrouch = Object.HasStateAuthority ? wantsCrouch : IsCrouching;

            bool coreAllowsSprint = CoreStabilizerRules.AllowsSprint(isCarryingCore)
                && EchoProtocol.Salvage.SalvageRunState.AllowsSprint(gameObject);
            var isSprintMoving =
                canInitiateAction
                && !effectiveCrouch
                && coreAllowsSprint
                && !NetworkPlayerFlashlight.IsResonating(gameObject)
                && !StaminaExhausted
                && input.SprintHeld
                && NetworkCurrentStamina
                    > _minStaminaToSprint
                && CanSprintInDirection(
                    input.Move)
                && direction.sqrMagnitude
                    > 0.01f;

            UpdateStaminaAuthoritative(isSprintMoving);

            if (StaminaExhausted)
            {
                isSprintMoving = false;
            }

            AnimationSprintHeld = isSprintMoving;

            var baseSpeed = effectiveCrouch
                ? EffectiveWalkSpeed * 0.55f
                : isSprintMoving
                    ? EffectiveSprintSpeed
                    : EffectiveWalkSpeed;
            var lobbyPlayer = lobbyState;
            var coreCarryMultiplier = 1f;
            if (isCarryingCore)
            {
                coreCarryMultiplier = lobbyPlayer != null && lobbyPlayer.IsStabilizerBuffed
                    ? CoreStabilizerRules.SpeedMultiplier
                    : 0.72f;
            }
            _controller.maxSpeed = baseSpeed * (lifeState?.MovementSpeedMultiplier ?? 1f)
                * coreCarryMultiplier * GetExternalSlowMultiplier()
                * EchoProtocol.Salvage.SalvageRunState.MovementMultiplier(gameObject);

            if (!FloodedWaterBoundary.TryMove(_controller, _unityCharacterController, direction))
                _controller.Move(direction);

            transform.rotation = lookRotation;
            LookPitch = Mathf.Clamp(input.LookPitch, -85f, 85f);

            var isMoving =
                canInitiateAction
                && direction.sqrMagnitude > 0.01f;

            var stabilizerProtected =
                lobbyPlayer != null
                && lobbyPlayer.IsStabilizerBuffed;

            if (Object.HasStateAuthority
                && (!isMoving || stabilizerProtected))
            {
                _hasLastMovementNoiseType = false;
                _nextMovementNoise = TickTimer.None;
            }

            if (Object.HasStateAuthority
                && isMoving
                && !stabilizerProtected)
            {
                var type = isCarryingCore
                    ? RuntimeNoiseType.CORE_CARRY
                    : effectiveCrouch
                        ? RuntimeNoiseType.CROUCH
                        : isSprintMoving
                            ? RuntimeNoiseType.SPRINT
                            : RuntimeNoiseType.WALK;

                var coreCarryIsStabilized =
                    type == RuntimeNoiseType.CORE_CARRY
                    && lobbyPlayer != null
                    && lobbyPlayer.IsCoreStabilized;

                var movementNoiseProfileChanged =
                    !_hasLastMovementNoiseType
                    || type != _lastMovementNoiseType
                    || (type == RuntimeNoiseType.CORE_CARRY
                        && coreCarryIsStabilized != _lastCoreCarryWasStabilized);

                if (movementNoiseProfileChanged
                    || _nextMovementNoise.ExpiredOrNotRunning(Runner))
                {
                    HostRuntimeNoiseService
                        .EnsureExists(MatchAuthorityRuntime.Instance)
                        .TryAccept(
                            Object.InputAuthority,
                            type,
                            RuntimeNoiseSourceOccurrenceKey.ForMovement(
                                Object.Id.ToString(),
                                type,
                                Runner.Tick.Raw),
                            transform.position,
                            out _);

                    var noiseInterval =
                        GetMovementNoiseInterval(
                            type,
                            coreCarryIsStabilized);

                    _nextMovementNoise =
                        TickTimer.CreateFromSeconds(
                            Runner,
                            noiseInterval);

                    _lastMovementNoiseType = type;
                    _lastCoreCarryWasStabilized = coreCarryIsStabilized;
                    _hasLastMovementNoiseType = true;
                }
            }
            if (_allowJump
                && (lifeState == null || lifeState.CanInitiateAction)
                && input.JumpPressed
                && _controller.Grounded)
            {
                _controller.Jump();
            }

            bool isDowned = lifeState != null && lifeState.IsDowned;
            ApplyCharacterControllerDimensions(
                isDowned ? _downedHeight : effectiveCrouch ? _crouchHeight : _standingHeight,
                immediate: false);
        }

        private void UpdateStaminaAuthoritative(bool isSprinting)
        {
            if (!Object.HasStateAuthority)
            {
                return;
            }

            var lifeState =
                GetComponent<NetworkPlayerLifeState>();

            if (lifeState != null
                && lifeState.DebugGodMode)
            {
                NetworkCurrentStamina =
                    MaxStamina;

                StaminaExhausted =
                    false;

                return;
            }
            float delta =
                Runner != null
                    ? Runner.DeltaTime
                    : Time.deltaTime;

            if (!StaminaExhausted
                && NetworkCurrentStamina
                    <= _minStaminaToSprint)
            {
                StaminaExhausted =
                    true;
            }

            if (StaminaExhausted)
            {
                NetworkCurrentStamina =
                    Mathf.Clamp(
                        NetworkCurrentStamina
                        + StaminaRegen
                        * delta,
                        0f,
                        MaxStamina);

                AnimationSprintHeld =
                    false;

                if (NetworkCurrentStamina
                    >= StaminaResumeThreshold)
                {
                    StaminaExhausted =
                        false;
                }

                return;
            }

            if (isSprinting)
            {
                NetworkCurrentStamina -=
                    SprintStaminaDrain
                    * delta;
            }
            else
            {
                NetworkCurrentStamina +=
                    StaminaRegen
                    * delta;
            }

            NetworkCurrentStamina =
                Mathf.Clamp(
                    NetworkCurrentStamina,
                    0f,
                    MaxStamina);

            if (NetworkCurrentStamina
                <= _minStaminaToSprint)
            {
                StaminaExhausted =
                    true;

                AnimationSprintHeld =
                    false;
            }
        }

        private void UpdateStaminaOffline(bool isSprinting)
        {
            float delta =
                Time.deltaTime;

            if (!_offlineStaminaExhausted
                && _offlineCurrentStamina
                    <= _minStaminaToSprint)
            {
                _offlineStaminaExhausted =
                    true;
            }

            if (_offlineStaminaExhausted)
            {
                _offlineCurrentStamina =
                    Mathf.Clamp(
                        _offlineCurrentStamina
                        + StaminaRegen
                        * delta,
                        0f,
                        MaxStamina);

                _offlineAnimationSprinting =
                    false;

                if (_offlineCurrentStamina
                    >= StaminaResumeThreshold)
                {
                    _offlineStaminaExhausted =
                        false;
                }

                return;
            }

            if (isSprinting)
            {
                _offlineCurrentStamina -=
                    SprintStaminaDrain
                    * delta;
            }
            else
            {
                _offlineCurrentStamina +=
                    StaminaRegen
                    * delta;
            }

            _offlineCurrentStamina =
                Mathf.Clamp(
                    _offlineCurrentStamina,
                    0f,
                    MaxStamina);

            if (_offlineCurrentStamina
                <= _minStaminaToSprint)
            {
                _offlineStaminaExhausted =
                    true;

                _offlineAnimationSprinting =
                    false;
            }
        }

        private static float GetMovementNoiseInterval(
            RuntimeNoiseType type,
            bool coreCarryIsStabilized)
        {
            switch (type)
            {
                case RuntimeNoiseType.SPRINT:
                    return 0.25f;

                case RuntimeNoiseType.WALK:
                    return 0.45f;

                case RuntimeNoiseType.CROUCH:
                    return 0.80f;

                case RuntimeNoiseType.CORE_CARRY:
                    return coreCarryIsStabilized
                        ? 1.00f
                        : 0.40f;

                default:
                    return 0.50f;
            }
        }

        [Rpc(RpcSources.InputAuthority | RpcSources.StateAuthority, RpcTargets.StateAuthority)]
        private void RpcSetAnimationPushing(NetworkBool active)
        {
            if (EchoProtocol.Cinematics.OpeningCutsceneCoordinator.IsGameplayBlocked) return;
            AnimationPushHeld = active;
        }

        [Rpc(RpcSources.InputAuthority | RpcSources.StateAuthority, RpcTargets.StateAuthority)]
        public void RpcRequestTeleport(Vector3 position, Quaternion rotation)
        {
            if (EchoProtocol.Cinematics.OpeningCutsceneCoordinator.IsGameplayBlocked) return;
            if (_controller != null)
            {
                _controller.Teleport(position, rotation);
            }
            else
            {
                transform.SetPositionAndRotation(position, rotation);
            }
            Physics.SyncTransforms();
        }

        [Rpc(RpcSources.InputAuthority | RpcSources.StateAuthority, RpcTargets.StateAuthority)]
        public void RpcRequestSetHiding(
            NetworkBool isHidden,
            ulong hideSpotId,
            Vector3 position,
            Quaternion rotation)
        {
            if (EchoProtocol.Cinematics.OpeningCutsceneCoordinator.IsGameplayBlocked) return;
            ulong previousSpotId = CurrentHideSpotId;

            if (isHidden)
            {
                if (hideSpotId == 0UL)
                {
                    RejectHideEnter(hideSpotId);
                    return;
                }

                if (!global::HidingSpot.TryResolveByStableId(
                        hideSpotId,
                        out var authoritativeSpot))
                {
                    RejectHideEnter(hideSpotId);
                    return;
                }

                ulong authoritativeSpotId = authoritativeSpot.StableId;

                if (authoritativeSpot.IsTemporarilyLockedOut())
                {
                    RejectHideEnter(hideSpotId);
                    return;
                }

                if (!global::HidingSpot.TryReserveNetworkSpot(
                        Runner,
                        authoritativeSpotId,
                        Object.InputAuthority))
                {
                    RejectHideEnter(hideSpotId);
                    return;
                }

                hideSpotId = authoritativeSpotId;

                if (!IsHidden)
                    foreach (var stalker in FindObjectsByType<EchoProtocol.AI.Stalker.Networking.StalkerFusionRuntime>())
                        if (stalker.Runner == Runner) stalker.ObserveCabinetEntry(this, authoritativeSpot);

                Transform hidePoint = authoritativeSpot.HidePoint;
                position = hidePoint.position;
                rotation = authoritativeSpot.FacingRotation;
            }
            else
            {
                position = transform.position;
                rotation = transform.rotation;

                if (previousSpotId != 0UL)
                {
                    if (global::HidingSpot.TryResolveByStableId(
                            previousSpotId,
                            out var authoritativeSpot))
                    {
                        Transform exitPoint = authoritativeSpot.ExitPoint;

                        if (exitPoint != null)
                        {
                            position = exitPoint.position;
                            rotation = authoritativeSpot.FacingRotation;
                        }
                    }

                    global::HidingSpot.ReleaseNetworkSpot(
                        Runner,
                        previousSpotId,
                        Object.InputAuthority);
                }
            }

            if (!isHidden && AEDV02ProtectedHideSpotId == previousSpotId && previousSpotId != 0)
            {
                if (System.Guid.TryParse(AEDV02HideTokenId.ToString(), out var tokenId))
                    EchoProtocol.AI.AED.AEDv2Authority.ExitV02HideToken(tokenId, previousSpotId, Runner.Tick.Raw / (double)Runner.TickRate);
                AEDV02HideProtectionTimer = TickTimer.None;
                AEDV02HideGraceTimer = TickTimer.CreateFromSeconds(Runner, (float)EchoProtocol.AI.Common.AED.AEDV02PilotPolicy.ProtectionGraceSeconds);
            }
            IsHidden = isHidden;
            CurrentHideSpotId = isHidden
                ? hideSpotId
                : 0UL;
            if (isHidden) TryActivateAEDV02HideProtection();

            if (_controller != null)
            {
                _controller.Teleport(position, rotation);
            }
            else
            {
                transform.SetPositionAndRotation(position, rotation);
            }
            Physics.SyncTransforms();
        }

        private void RejectHideEnter(
            ulong hideSpotId)
        {
            if (Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority
                || !Object.InputAuthority.IsValid)
            {
                return;
            }

            RpcRejectHideEnterLocal(
                Object.InputAuthority,
                hideSpotId);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
        private void RpcRejectHideEnterLocal(
            [RpcTarget] PlayerRef targetPlayer,
            ulong hideSpotId)
        {
            var hiding = GetComponent<PlayerHidingController>();
            hiding?.CancelRejectedEnter(hideSpotId);
        }

        public void ApplyGameplaySpawnViewAuthoritative(Quaternion spawnRotation)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority) return;
            RpcApplyGameplaySpawnView(spawnRotation.eulerAngles.y);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
        private void RpcApplyGameplaySpawnView(float yaw)
        {
            _pendingGameplaySpawnYaw = Mathf.Repeat(yaw, 360f);
            BindLocalPlayerCameraIfNeeded();
            ApplyPendingGameplaySpawnView();
        }

        private void ApplyPendingGameplaySpawnView()
        {
            if (!_pendingGameplaySpawnYaw.HasValue || _playerCamera == null) return;
            _playerCamera.SetRotation(_pendingGameplaySpawnYaw.Value, 0f);
            _pendingGameplaySpawnYaw = null;
        }

        public bool TryForceExitHidingAuthoritative(
            Vector3 position,
            Quaternion rotation)
        {
            if (Runner == null
                || Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority)
            {
                return false;
            }

            if (BlocksAEDV02HideForceExit()) return false;

            ulong previousSpotId = CurrentHideSpotId;

            IsHidden = false;
            CurrentHideSpotId = 0UL;

            if (previousSpotId != 0UL)
            {
                global::HidingSpot.ReleaseNetworkSpot(
                    Runner,
                    previousSpotId,
                    Object.InputAuthority);
            }

            if (_controller != null)
            {
                _controller.Teleport(position, rotation);
            }
            else
            {
                transform.SetPositionAndRotation(position, rotation);
            }

            Physics.SyncTransforms();

            if (Object.InputAuthority.IsValid)
            {
                RpcForceExitHidingLocal(Object.InputAuthority);
            }

            return true;
        }

        public bool TryActivateAEDV02HideProtection()
        {
            if (Runner == null || Object == null || !Object.IsValid || !Object.HasStateAuthority || !IsHidden ||
                MatchAuthorityRuntime.Instance == null || !MatchAuthorityRuntime.Instance.TryProtectAEDV02Hiding(this, out var token)) return false;
            double now = Runner.Tick.Raw / (double)Runner.TickRate;
            bool newToken = AEDV02HideTokenId.ToString() != token.TokenId.ToString("N");
            AEDV02HideTokenId = token.TokenId.ToString("N"); AEDV02ProtectedHideSpotId = token.HideSpotId;
            AEDV02HidePlanRevision = token.PlanRevision; AEDV02HideGrantsUsed = token.GrantOrdinal;
            AEDV02HideProtectionTimer = token.ExpiresSeconds > now && !token.VoluntaryExit ? TickTimer.CreateFromSeconds(Runner, (float)(token.ExpiresSeconds - now)) : TickTimer.None;
            AEDV02HideGraceTimer = token.GraceUntilSeconds > now ? TickTimer.CreateFromSeconds(Runner, (float)(token.GraceUntilSeconds - now)) : TickTimer.None;
            if (newToken) Debug.Log($"[AED_V02][P4_TOKEN] match={token.MatchId:D} token={token.TokenId:N} actor={Object.InputAuthority.PlayerId} spot={token.HideSpotId} revision={token.PlanRevision} quota={token.GrantOrdinal} ttl={token.ExpiresSeconds - now:F2}");
            return true;
        }

        public bool BlocksAEDV02HideForceExit()
        {
            if (Runner == null || Object == null || !Object.IsValid || !Object.HasStateAuthority || !IsHidden || CurrentHideSpotId == 0) return false;
            TryActivateAEDV02HideProtection();
            return AEDV02ProtectedHideSpotId == CurrentHideSpotId && !AEDV02HideGraceTimer.ExpiredOrNotRunning(Runner);
        }
        public float AEDV02HideProtectionRemaining => Runner != null ? AEDV02HideGraceTimer.RemainingTime(Runner) ?? 0 : 0;

        public bool TryBroadcastHideSpotLockoutAuthoritative(
            ulong hideSpotId,
            float durationSeconds)
        {
            if (hideSpotId == 0UL
                || durationSeconds <= 0f
                || Runner == null
                || Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority)
            {
                return false;
            }

            // Apply immediately on StateAuthority.
            global::HidingSpot.BeginTemporaryLockoutByStableId(
                hideSpotId,
                durationSeconds);

            RpcApplyHideSpotLockout(
                hideSpotId,
                durationSeconds);

            return true;
        }

        [Rpc(
            RpcSources.StateAuthority,
            RpcTargets.All)]
        private void RpcApplyHideSpotLockout(
            ulong hideSpotId,
            float durationSeconds)
        {
            global::HidingSpot.BeginTemporaryLockoutByStableId(
                hideSpotId,
                durationSeconds);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
        private void RpcForceExitHidingLocal(
            [RpcTarget] PlayerRef targetPlayer)
        {
            GetComponent<PlayerHidingController>()?.ApplyAuthoritativeExitLocal();
        }

        public void TeleportAuthoritative(Vector3 position, Quaternion rotation)
        {
            if (Runner != null && Object != null && Object.IsValid)
            {
                if (Object.HasStateAuthority)
                {
                    if (_controller != null)
                    {
                        _controller.Teleport(position, rotation);
                    }
                    else
                    {
                        transform.SetPositionAndRotation(position, rotation);
                    }
                    Physics.SyncTransforms();
                }
                else
                {
                    RpcRequestTeleport(position, rotation);

                    if (_unityCharacterController != null)
                    {
                        bool wasEnabled = _unityCharacterController.enabled;
                        _unityCharacterController.enabled = false;
                        transform.SetPositionAndRotation(position, rotation);
                        _unityCharacterController.enabled = wasEnabled;
                    }
                    else
                    {
                        transform.SetPositionAndRotation(position, rotation);
                    }
                    Physics.SyncTransforms();
                }
            }
            else
            {
                if (_unityCharacterController != null)
                {
                    bool wasEnabled = _unityCharacterController.enabled;
                    _unityCharacterController.enabled = false;
                    transform.SetPositionAndRotation(position, rotation);
                    _unityCharacterController.enabled = wasEnabled;
                }
                else
                {
                    transform.SetPositionAndRotation(position, rotation);
                }
                Physics.SyncTransforms();
            }
        }

        public override void Render()
        {
            if (_upperBodyAim == null)
            {
                _upperBodyAim = GetComponentInChildren<PlayerUpperBodyAim>(true);
            }

            if (_upperBodyAim == null)
            {
                return;
            }

            if (Object.HasInputAuthority)
            {
                if (_playerCamera == null)
                {
                    BindLocalPlayerCameraIfNeeded();
                }

                if (_playerCamera != null)
                {
                    _upperBodyAim.ClearExternalAim();
                    return;
                }
            }

            Vector3 aimOrigin = transform.position + Vector3.up * 1.55f;
            Vector3 aimForward = Quaternion.Euler(LookPitch, transform.eulerAngles.y, 0f) * Vector3.forward;
            _upperBodyAim.SetExternalAim(aimOrigin, aimForward);
        }

        private void HandleNetworkSceneLoadDone(NetworkRunner runner)
        {
            if (Object != null && Object.IsValid && Object.HasInputAuthority)
            {
                ActivateLocalInput(
                    preserveReplicatedState: true);
            }
        }

        private void BindLocalPlayerCameraIfNeeded()
        {
            if (Object != null && Object.IsValid && !Object.HasInputAuthority) return;

            var playerCamera = FindLocalPlayerCamera();
            if (playerCamera == null) return;
            _playerCamera = playerCamera;

            playerCamera.SetTarget(transform);
            ApplyPendingGameplaySpawnView();
            RuntimeLog.Log(
                RuntimeLogCategory.PlayerMovement,
                $"[NetworkMovement] Bound local PlayerCamera to player.");
        }

        private static PlayerCamera FindLocalPlayerCamera()
        {
            var mainCamera = Camera.main;
            if (mainCamera != null && mainCamera.TryGetComponent(out PlayerCamera playerCamera))
            {
                return playerCamera;
            }

            return UnityEngine.Object.FindAnyObjectByType<PlayerCamera>(FindObjectsInactive.Exclude);
        }

        private void ApplyCharacterControllerDimensions(float targetHeight, bool immediate)
        {
            if (_unityCharacterController == null) return;

            targetHeight = Mathf.Max(0.1f, targetHeight);
            if (immediate)
            {
                _unityCharacterController.height = targetHeight;
            }
            else
            {
                float deltaTime = Runner != null ? Runner.DeltaTime : Time.deltaTime;
                _unityCharacterController.height = Mathf.Lerp(
                    _unityCharacterController.height,
                    targetHeight,
                    _crouchTransitionSpeed * deltaTime);
            }

            _unityCharacterController.center = Vector3.up * ((_unityCharacterController.height - _standingHeight) * 0.5f);
        }

#if AED_V02_PILOT_HARNESS
        public void RestoreNativeInput()
        {
            if (Object != null && Object.IsValid && Object.HasInputAuthority)
                _bootstrap?.RegisterLocalInputProvider(Object, ReadLocalInput);
        }
#endif
        private NetworkPlayerInput ReadLocalInput()
        {
            if (!Object.HasInputAuthority) return default;
            var life = GetComponent<NetworkPlayerLifeState>();
            if (life != null && !life.CanMove) return default;

            var hiding = GetComponent<PlayerHidingController>();
            bool isHidden = IsHidden || (hiding != null && hiding.IsHidden);
            if (isHidden || PlayerInteractionControlLock.IsGameplayInputBlocked(gameObject))
            {
                return new NetworkPlayerInput
                {
                    Move = Vector2.zero,
                    LookYaw = _playerCamera != null ? _playerCamera.Yaw : transform.eulerAngles.y,
                    LookPitch = _playerCamera != null ? _playerCamera.Pitch : 0f,
                    JumpPressed = false,
                    SprintHeld = false,
                    CrouchHeld = IsCrouching,
                };
            }

            return new NetworkPlayerInput
            {
                Move = _moveAction?.ReadValue<Vector2>() ?? Vector2.zero,
                LookYaw = _playerCamera != null
                    ? _playerCamera.Yaw
                    : transform.eulerAngles.y,
                LookPitch = _playerCamera != null
                    ? _playerCamera.Pitch
                    : 0f,
                JumpPressed = _allowJump && (_jumpAction?.WasPressedThisFrame() ?? false),
                SprintHeld = _sprintAction?.IsPressed() ?? false,
                ResonanceHeld = Application.isFocused && Keyboard.current != null && Keyboard.current.qKey.isPressed
                    && !PlayerInteractionControlLock.IsGameplayInputBlocked(gameObject),
                CrouchHeld = (NetworkPlayerFlashlight.IsResonating(gameObject) || CoreStabilizerRules.AllowsCrouch(
                    IsCarryingCore(), IsHoldingCoreStabilizer())) && IsCrouchPressed(),
            };
        }

        private bool IsCarryingCore()
        {
            var lobbyState = GetComponent<LobbyPlayerState>();
            if (lobbyState != null && lobbyState.Object != null && lobbyState.Object.IsValid)
            {
                return lobbyState.CarriedCoreId.IsValid;
            }

            var legacyCarrier = GetComponent<PlayerEnergyCoreCarrier>() ?? GetComponentInParent<PlayerEnergyCoreCarrier>();
            return legacyCarrier != null && legacyCarrier.IsCarrying;
        }

        private bool IsHoldingCoreStabilizer()
        {
            var lobbyState = GetComponent<LobbyPlayerState>();
            if (lobbyState != null && lobbyState.Object != null && lobbyState.Object.IsValid)
            {
                return lobbyState.ToolId == LobbyPlayerState.CoreStabilizerToolId;
            }

            var inventory = GetComponent<PlayerInventory>() ?? GetComponentInParent<PlayerInventory>();
            return inventory != null
                && PlayerInventory.ResolveToolId(inventory.TeamToolSlot) == LobbyPlayerState.CoreStabilizerToolId;
        }

        private bool IsCrouchPressed()
        {
            if (_crouchAction != null && _crouchAction.IsPressed())
            {
                return true;
            }

            return GameplayInputSettings.IsPressed(GameplayAction.Crouch);
        }
    }
}
