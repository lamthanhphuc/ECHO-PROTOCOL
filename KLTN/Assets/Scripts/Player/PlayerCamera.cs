using EchoProtocol.Settings;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Serialization;

public class PlayerCamera : MonoBehaviour
{
    [SerializeField] private Transform target;
    [SerializeField] private InputActionAsset inputActions;
    [SerializeField] private float mouseSensitivity = 0.12f;
    [SerializeField] private float eyeHeight = 1.65f;
    [SerializeField] private float crouchEyeHeight = 1.3f;
    [SerializeField] private float downedEyeHeight = 0.75f;
    [SerializeField] private float eyeHeightTransitionSpeed = 10f;
    [SerializeField] private float minPitch = -45f;
    [SerializeField] private float maxPitch = 45f;
    [SerializeField] private float cameraForwardOffset = 0.13f;
    [SerializeField] private float crouchCameraForwardOffset = 0.25f;
    [SerializeField] private float crouchCameraRightOffset = 0.2f;
    [SerializeField] private float downedCameraRightOffset = 0.1f;
    [SerializeField] private float downedCameraForwardOffset = 0.4f;
    [SerializeField] private float downedLockedPitch = 0f;
    [SerializeField, Min(0.5f)] private float spectateThirdPersonDistance = 4.5f;
    [SerializeField, Min(0.2f)] private float spectateThirdPersonHeight = 2.1f;
    [SerializeField, Min(0.2f)] private float spectateLookAtHeight = 1.35f;
    [SerializeField, Min(0.02f)] private float spectateCameraCollisionRadius = 0.25f;
    [SerializeField, Min(0f)] private float spectateCameraCollisionPadding = 0.12f;
    [SerializeField] private LayerMask spectateCameraCollisionMask = ~0;
    [SerializeField] private float nearClipPlane = 0.03f;
    [FormerlySerializedAs("useLimitedVisionEffect")]
    [SerializeField] private bool useWorldDarkness = true;
    [SerializeField] private bool lockCursorOnEnable = true;

    private InputAction _lookAction;
    private PlayerMovement _playerMovement;
    private EchoProtocol.Networking.NetworkPlayerMovement _networkMovement;
    private CharacterController _characterController;
    private EchoProtocol.Networking.NetworkPlayerLifeState _networkLifeState;
    private PlayerDownState _playerDownState;
    private PlayerAnimatorDriver _animatorDriver;
    private Animator _targetAnimator;
    private static readonly int IsRevivingHash = Animator.StringToHash("IsReviving");
    private float _pitch;
    private float _yaw;
    private float _currentEyeHeight;
    private float _currentRightOffset;
    private float? _forcedEyeHeight;
    private float? _clampedYawCenter;
    private float _clampedYawRange;
    private float? _lockedPitch;
    private bool _driveTargetRotation = true;
    private bool _spectateThirdPerson;
    private bool _wasGameplayScene;
    private PlayerCameraFeedback _feedback;

    public float Yaw => _yaw;
    public float Pitch => _pitch;
    public Transform Target => target;
    public void SetTarget(Transform newTarget)
    {
        SetTarget(newTarget, true);
    }

    public void SetTarget(Transform newTarget, bool driveTargetRotation)
    {
        target = newTarget;
        _driveTargetRotation = driveTargetRotation;
        _playerMovement = target != null ? target.GetComponent<PlayerMovement>() : null;
        _networkMovement = target != null ? target.GetComponent<EchoProtocol.Networking.NetworkPlayerMovement>() : null;
        _characterController = target != null ? target.GetComponent<CharacterController>() : null;
        _networkLifeState = target != null ? target.GetComponent<EchoProtocol.Networking.NetworkPlayerLifeState>() : null;
        _playerDownState = target != null ? target.GetComponent<PlayerDownState>() : null;
        _animatorDriver = target != null ? target.GetComponentInChildren<PlayerAnimatorDriver>() : null;
        _targetAnimator = target != null ? target.GetComponentInChildren<Animator>() : null;

        if (target != null)
        {
            _yaw = target.eulerAngles.y;
        }

        EnsurePrimaryCamera();

        Camera cameraComponent = GetComponent<Camera>();
        if (cameraComponent != null)
        {
            cameraComponent.nearClipPlane = Mathf.Max(0.01f, nearClipPlane);
        }

        EnsureWorldDarkness();
    }

    public void SetSpectateThirdPerson(bool enabled)
    {
        _spectateThirdPerson = enabled;
    }

    public bool AutoFindTarget()
    {
        // 1. Uu tien tim NetworkPlayerMovement
        var netMovements = Object.FindObjectsByType<EchoProtocol.Networking.NetworkPlayerMovement>(FindObjectsInactive.Exclude);
        foreach (var nm in netMovements)
        {
            if (nm != null && nm.gameObject.activeInHierarchy)
            {
                var networkObject = nm.Object;
                if (networkObject == null) continue;

                bool hasLocalInputAuthority;
                try
                {
                    hasLocalInputAuthority = networkObject.IsValid && networkObject.HasInputAuthority;
                }
                catch (System.ArgumentOutOfRangeException)
                {
                    // Fusion may invalidate an old Runner during Host Migration.
                    continue;
                }

                if (hasLocalInputAuthority)
                {
                    SetTarget(nm.transform);
                    return true;
                }
            }
        }

        // Never attach to an arbitrary remote player while Fusion owns the session.
        var bootstrap = EchoProtocol.Networking.NetworkBootstrap.Instance;
        if (bootstrap != null
            && (bootstrap.HasRunningRunner
                || bootstrap.State != EchoProtocol.Networking.NetworkSessionState.Disconnected
                || EchoProtocol.Networking.NetworkBootstrap.IsHostMigrationReconciliationPending))
        {
            return false;
        }

        // 2. Tim GameObject co Tag Player
        var players = GameObject.FindGameObjectsWithTag("Player");
        foreach (var p in players)
        {
            if (p != null && p.activeInHierarchy)
            {
                SetTarget(p.transform);
                return true;
            }
        }

        // 3. Tim PlayerMovement
        var pm = Object.FindAnyObjectByType<PlayerMovement>();
        if (pm != null && pm.gameObject.activeInHierarchy)
        {
            SetTarget(pm.transform);
            return true;
        }

        return false;
    }

    private void Awake()
    {
        _currentEyeHeight = eyeHeight;

        EnsurePrimaryCamera();

        Camera cameraComponent = GetComponent<Camera>();
        if (cameraComponent != null)
        {
            cameraComponent.nearClipPlane = Mathf.Max(0.01f, nearClipPlane);
        }

        if (inputActions != null)
        {
            InputActionMap playerMap = inputActions.FindActionMap("Player", false);
            _lookAction = playerMap?.FindAction("Look", false);
        }

        if (_lookAction == null)
        {
            _lookAction = new InputAction("Look", InputActionType.Value, "<Mouse>/delta");
        }

        if (target == null || !target.gameObject.activeInHierarchy)
        {
            AutoFindTarget();
        }
        else
        {
            SetTarget(target);
        }
    }

    private void OnEnable()
    {
        EnsurePrimaryCamera();
        EnsureWorldDarkness();

        if (target == null || !target.gameObject.activeInHierarchy)
        {
            AutoFindTarget();
        }

        _lookAction?.Enable();

        _wasGameplayScene = IsGameplayActive();
        if (_wasGameplayScene && lockCursorOnEnable && !PlayerInteractionControlLock.ShouldUnlockCursor)
        {
            LockCursor();
        }
        else if (!_wasGameplayScene)
        {
            UnlockCursor();
        }
    }

    private void OnDisable()
    {
        _lookAction?.Disable();
        if (_feedback != null) _feedback.Apply(null, false, false);
        UnlockCursor();
    }

    private void Update()
    {
        bool gameplayScene = IsGameplayActive();
        if (!gameplayScene)
        {
            if (_wasGameplayScene || Cursor.lockState != CursorLockMode.None) UnlockCursor();
            _wasGameplayScene = false;
            return;
        }
        if (!_wasGameplayScene)
        {
            _wasGameplayScene = true;
            if (lockCursorOnEnable && !PlayerInteractionControlLock.ShouldUnlockCursor) LockCursor();
        }

        if (PlayerInteractionControlLock.ShouldUnlockCursor)
        {
            UnlockCursor();
            return;
        }

        if (PlayerInteractionControlLock.IsGameplayInputBlocked())
        {
            return;
        }

        if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
        {
            LockCursor();
        }
    }

    private void LateUpdate()
    {
        if (target == null || !target.gameObject.activeInHierarchy)
        {
            AutoFindTarget();
            if (target == null)
            {
                if (_feedback != null) _feedback.Apply(null, false, false);
                return;
            }
        }

        Vector2 lookInput = _lookAction != null
            ? _lookAction.ReadValue<Vector2>()
            : Vector2.zero;
        if (PlayerInteractionControlLock.IsGameplayInputBlocked()) lookInput = Vector2.zero;

        if (_networkLifeState != null && (_networkLifeState.IsCaught || _networkLifeState.IsEliminated))
            lookInput = Vector2.zero;

        if (_lookAction?.activeControl?.device is Pointer)
            lookInput = GameplayInputSettings.ApplyLookSettings(lookInput, Time.unscaledDeltaTime);
        float yawDelta = lookInput.x * mouseSensitivity;
        float pitchDelta = lookInput.y * mouseSensitivity;

        if (_clampedYawCenter.HasValue)
        {
            float targetYaw = _yaw + yawDelta;
            float offset = Mathf.DeltaAngle(_clampedYawCenter.Value, targetYaw);
            offset = Mathf.Clamp(offset, -_clampedYawRange, _clampedYawRange);
            _yaw = Mathf.Repeat(_clampedYawCenter.Value + offset, 360f);
        }
        else
        {
            _yaw = Mathf.Repeat(_yaw + yawDelta, 360f);
        }

        if (_lockedPitch.HasValue)
        {
            _pitch = _lockedPitch.Value;
        }
        else
        {
            _pitch = Mathf.Clamp(_pitch - pitchDelta, minPitch, maxPitch);
        }

        if (_networkLifeState == null && target != null)
        {
            _networkLifeState = target.GetComponent<EchoProtocol.Networking.NetworkPlayerLifeState>();
        }
        if (_networkMovement == null && target != null)
        {
            _networkMovement = target.GetComponent<EchoProtocol.Networking.NetworkPlayerMovement>();
        }
        if (_playerMovement == null && target != null)
        {
            _playerMovement = target.GetComponent<PlayerMovement>();
        }
        if (_playerDownState == null && target != null)
        {
            _playerDownState = target.GetComponent<PlayerDownState>();
        }

        if (_animatorDriver == null && target != null) _animatorDriver = target.GetComponentInChildren<PlayerAnimatorDriver>();
        if (_targetAnimator == null && target != null) _targetAnimator = target.GetComponentInChildren<Animator>();

        bool isDowned = (_networkLifeState != null && _networkLifeState.IsDowned)
            || (_playerDownState != null && _playerDownState.IsDowned);
        bool isCrouching = (_playerMovement != null && _playerMovement.IsCrouching)
            || (_networkMovement != null && _networkMovement.IsAnimationCrouching);
        bool isReviving = (_animatorDriver != null && _animatorDriver.IsReviving)
            || (_targetAnimator != null && _targetAnimator.isActiveAndEnabled && _targetAnimator.GetBool(IsRevivingHash));

        if (isDowned && !_spectateThirdPerson)
        {
            _pitch = Mathf.Clamp(downedLockedPitch, minPitch, maxPitch);
        }

        float targetEyeHeight =
            _forcedEyeHeight ??
            (isDowned
                ? downedEyeHeight
                : ((isCrouching || isReviving)
                    ? crouchEyeHeight
                    : eyeHeight));
        float targetRightOffset = isDowned
            ? downedCameraRightOffset
            : isCrouching
                ? crouchCameraRightOffset
                : 0f;
        float targetForwardOffset = isDowned
            ? downedCameraForwardOffset
            : isCrouching
                ? crouchCameraForwardOffset
                : cameraForwardOffset;

        _currentEyeHeight = Mathf.Lerp(
            _currentEyeHeight,
            targetEyeHeight,
            eyeHeightTransitionSpeed * Time.deltaTime);
        _currentRightOffset = Mathf.Lerp(
            _currentRightOffset,
            targetRightOffset,
            eyeHeightTransitionSpeed * Time.deltaTime);

        float feetYOffset = 0f;

        if (_characterController != null)
        {
            feetYOffset =
                _characterController.center.y -
                (_characterController.height * 0.5f);
        }
        else
        {
            _characterController = target.GetComponent<CharacterController>();

            feetYOffset = _characterController != null
                ? _characterController.center.y -
                  (_characterController.height * 0.5f)
                : -1.0f;
        }

        if (_spectateThirdPerson && !_driveTargetRotation)
        {
            var yawRotation = Quaternion.Euler(0f, _yaw, 0f);
            var lookAt = target.position + Vector3.up * spectateLookAtHeight;
            Vector3 desiredPosition =
                target.position
                + Vector3.up * spectateThirdPersonHeight
                - yawRotation * Vector3.forward * spectateThirdPersonDistance;
            transform.position = ResolveSpectateCameraPosition(lookAt, desiredPosition);
            transform.rotation = Quaternion.LookRotation(
                (lookAt - transform.position).normalized,
                Vector3.up);
        }
        else
        {
            transform.position =
                target.position +
                Vector3.up * (feetYOffset + _currentEyeHeight) +
                Quaternion.Euler(0f, _yaw, 0f)
                * (Vector3.forward * Mathf.Max(0f, targetForwardOffset)
                   + Vector3.right * _currentRightOffset);

            transform.rotation =
                Quaternion.Euler(_pitch, _yaw, 0f);
        }

        if (_feedback == null) _feedback = gameObject.AddComponent<PlayerCameraFeedback>();
        _feedback.Apply(target, _driveTargetRotation && !_spectateThirdPerson, isReviving);

        if (target != null && _driveTargetRotation)
        {
            target.rotation = Quaternion.Euler(0f, _yaw, 0f);
        }
    }

    private static void LockCursor()
    {
        if (EchoProtocol.UI.Credits.CreditsController.BlocksGameplayInput) return;
        Cursor.lockState = CursorLockMode.Locked;
        Cursor.visible = false;
    }

    private static bool IsGameplayActive()
    {
        var bootstrap = EchoProtocol.Networking.NetworkBootstrap.Instance;
        return bootstrap != null
            && bootstrap.State == EchoProtocol.Networking.NetworkSessionState.InMatch
            && EchoProtocol.Networking.LobbyMapCatalog.IsGameplayScene(
                UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
    }

    private static void UnlockCursor()
    {
        if (EchoProtocol.UI.Credits.CreditsController.BlocksGameplayInput) return;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    public void SetForcedEyeHeight(float height)
    {
        _forcedEyeHeight = Mathf.Max(0.05f, height);
    }

    public void ClearForcedEyeHeight()
    {
        _forcedEyeHeight = null;
    }

    public void SetRotation(float yaw, float pitch = 0f)
    {
        _yaw = Mathf.Repeat(yaw, 360f);
        if (_clampedYawCenter.HasValue)
        {
            float offset = Mathf.DeltaAngle(_clampedYawCenter.Value, _yaw);
            offset = Mathf.Clamp(offset, -_clampedYawRange, _clampedYawRange);
            _yaw = Mathf.Repeat(_clampedYawCenter.Value + offset, 360f);
        }

        if (_lockedPitch.HasValue)
        {
            _pitch = _lockedPitch.Value;
        }
        else
        {
            _pitch = Mathf.Clamp(pitch, minPitch, maxPitch);
        }

        if (target != null && _driveTargetRotation)
        {
            target.rotation = Quaternion.Euler(0f, _yaw, 0f);
        }
    }

    public void LockPitch(float pitch = 0f)
    {
        _lockedPitch = Mathf.Clamp(pitch, minPitch, maxPitch);
        _pitch = _lockedPitch.Value;
    }

    public void UnlockPitch()
    {
        _lockedPitch = null;
    }

    public void SetYawLimit(float centerYaw, float maxOffsetDegrees)
    {
        _clampedYawCenter = Mathf.Repeat(centerYaw, 360f);
        _clampedYawRange = Mathf.Max(1f, Mathf.Abs(maxOffsetDegrees));

        float offset = Mathf.DeltaAngle(_clampedYawCenter.Value, _yaw);
        offset = Mathf.Clamp(offset, -_clampedYawRange, _clampedYawRange);
        _yaw = Mathf.Repeat(_clampedYawCenter.Value + offset, 360f);

        if (target != null && _driveTargetRotation)
        {
            target.rotation = Quaternion.Euler(0f, _yaw, 0f);
        }
    }

    public void ClearYawLimit()
    {
        _clampedYawCenter = null;
    }

    private void OnValidate()
    {
        Camera cameraComponent = GetComponent<Camera>();
        if (cameraComponent != null)
        {
            cameraComponent.nearClipPlane = Mathf.Max(0.01f, nearClipPlane);
        }
    }

    private void EnsureWorldDarkness()
    {
        if (!useWorldDarkness || GetComponent<PlayerWorldDarknessController>() != null)
        {
            return;
        }

        gameObject.AddComponent<PlayerWorldDarknessController>();
    }

    private Vector3 ResolveSpectateCameraPosition(Vector3 lookAt, Vector3 desiredPosition)
    {
        Vector3 offset = desiredPosition - lookAt;
        float distance = offset.magnitude;
        if (distance <= 0.001f)
        {
            return desiredPosition;
        }

        Vector3 direction = offset / distance;
        float radius = Mathf.Max(0.02f, spectateCameraCollisionRadius);
        if (Physics.SphereCast(
                lookAt,
                radius,
                direction,
                out RaycastHit hit,
                distance,
                spectateCameraCollisionMask,
                QueryTriggerInteraction.Ignore))
        {
            float safeDistance = Mathf.Max(0.05f, hit.distance - spectateCameraCollisionPadding);
            return lookAt + direction * safeDistance;
        }

        return desiredPosition;
    }

    private void EnsurePrimaryCamera()
    {
        Camera cameraComponent = GetComponent<Camera>();
        if (cameraComponent == null)
        {
            return;
        }

        if (!CompareTag("MainCamera"))
        {
            tag = "MainCamera";
        }

        cameraComponent.enabled = true;

        AudioListener listener = GetComponent<AudioListener>();
        if (listener != null)
        {
            listener.enabled = true;
        }

        var cameras = Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude);
        foreach (Camera otherCamera in cameras)
        {
            if (otherCamera == null || otherCamera == cameraComponent || !otherCamera.CompareTag("MainCamera"))
            {
                continue;
            }

            otherCamera.enabled = false;

            AudioListener otherListener = otherCamera.GetComponent<AudioListener>();
            if (otherListener != null)
            {
                otherListener.enabled = false;
            }
        }
    }
}
