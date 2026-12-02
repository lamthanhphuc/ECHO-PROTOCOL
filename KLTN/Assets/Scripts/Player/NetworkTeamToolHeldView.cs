using EchoProtocol.Networking;
using Fusion;
using UnityEngine;
using UnityEngine.Rendering;

[DisallowMultipleComponent, DefaultExecutionOrder(100)]
public sealed class NetworkTeamToolHeldView : MonoBehaviour
{
    [SerializeField] private LobbyPlayerState lobbyState;
    [SerializeField] private PlayerHeldItemAnchor heldItemAnchor;
    [SerializeField] private NetworkPlayerMovement networkMovement;
    [SerializeField] private Animator animator;

    [Header("Tool Visuals (gÃƒÆ’Ã‚Â¡n prefab trong Inspector)")]
    [SerializeField] private GameObject toolVisual_1; // FIELD_SCANNER ÃƒÂ¢Ã¢â€šÂ¬Ã¢â‚¬Å“ giÃƒÂ¡Ã‚Â»Ã‚Â¯ placeholder nÃƒÂ¡Ã‚ÂºÃ‚Â¿u chÃƒâ€ Ã‚Â°a cÃƒÆ’Ã‚Â³ prefab
    [SerializeField] private GameObject toolVisual_2; // NOISE_MAKER ÃƒÂ¢Ã¢â€šÂ¬Ã¢â‚¬Å“ DistressBeaconClosed
    [SerializeField] private GameObject toolVisual_3; // FIRST_AID_KIT ÃƒÂ¢Ã¢â€šÂ¬Ã¢â‚¬Å“ FirstAidKit_Red
    [SerializeField] private GameObject toolVisual_4; // DOOR_JAMMER ÃƒÂ¢Ã¢â€šÂ¬Ã¢â‚¬Å“ giÃƒÂ¡Ã‚Â»Ã‚Â¯ placeholder
    [SerializeField] private GameObject toolVisual_6; // CORE_STABILIZER ÃƒÂ¢Ã¢â€šÂ¬Ã¢â‚¬Å“ PF_CoreStabilizer_Device_Animated

    [Header("Fallback Placeholder Size")]
    [SerializeField] private Vector3 localPosition = new Vector3(0.04f, 0.02f, 0.12f);
    [SerializeField] private Vector3 localEulerAngles = new Vector3(0f, 90f, -18f);
    [SerializeField] private Vector3 localScale = new Vector3(0.12f, 0.22f, 0.34f);
    [Header("Field Scanner Transform")]
    [SerializeField] private Vector3 fieldScannerLocalPosition = new Vector3(-0.003f, 0.291f, 0.118f);
    [SerializeField] private Vector3 fieldScannerLocalEulerAngles = new Vector3(184.192f, 99.672f, -5.550995f);
    [SerializeField] private Vector3 fieldScannerLocalScale = new Vector3(3f, 3f, 3f);
    [SerializeField] private Vector3 fieldScannerChildLocalPosition = new Vector3(0f, 0.04f, 0f);
    [SerializeField] private Vector3 fieldScannerChildLocalEulerAngles = Vector3.zero;
    [SerializeField] private Vector3 fieldScannerChildLocalScale = Vector3.one;
    [SerializeField] private Vector3 noiseMakerLocalPosition = new Vector3(0.018f, 0.16f, 0.02f);
    [SerializeField] private Vector3 noiseMakerLocalEulerAngles = new Vector3(6.176f, 93.2f, 94.562f);
    [SerializeField] private Vector3 noiseMakerLocalScale = new Vector3(0.7f, 0.7f, 0.7f);
    [SerializeField] private Vector3 firstAidLocalPosition = new Vector3(0.035f, 0.16f, 0.14f);
    [SerializeField] private Vector3 firstAidLocalEulerAngles = new Vector3(8f, 92f, 170f);
    [SerializeField] private Vector3 firstAidLocalScale = new Vector3(0.15f, 0.15f, 0.3f);
    [SerializeField] private Vector3 firstAidChildLocalPosition = Vector3.zero;
    [SerializeField] private Vector3 firstAidChildLocalEulerAngles = Vector3.zero;
    [SerializeField] private Vector3 firstAidChildLocalScale = Vector3.one;
    [SerializeField] private Vector3 plankLocalPosition = new Vector3(0.022f, 0.172f, 0.034f);
    [SerializeField] private Vector3 plankLocalEulerAngles = new Vector3(90f, 0f, 90f);
    [SerializeField] private Vector3 plankLocalScale = new Vector3(5f, 5f, 5f);
    [SerializeField] private Vector3 plankChildLocalPosition = Vector3.zero;
    [SerializeField] private Vector3 plankChildLocalEulerAngles = Vector3.zero;
    [SerializeField] private Vector3 plankChildLocalScale = Vector3.one;
    [Header("Core Stabilizer Transform")]
    [SerializeField] private Vector3 coreStabilizerLocalPosition = Vector3.zero;
    [SerializeField] private Vector3 coreStabilizerLocalEulerAngles = new Vector3(0f, 90f, 0f);
    [SerializeField] private Vector3 coreStabilizerLocalScale = new Vector3(0.45f, 0.45f, 0.45f);

    private GameObject _visual;
    private int _shownToolId;
    private NetworkObject _networkObject;
    private PlayerInventory _localInventory;
    private PlayerHeldItemView _localHeldItemView;
    private bool _wasPushing;
    private bool _wasEquipmentSelected;
    private static readonly int IsPushingHash = Animator.StringToHash("IsPushing");

    private void Awake()
    {
        if (lobbyState == null) lobbyState = GetComponentInParent<LobbyPlayerState>();
        if (heldItemAnchor == null) heldItemAnchor = GetComponentInParent<PlayerHeldItemAnchor>();
        if (heldItemAnchor == null) heldItemAnchor = gameObject.AddComponent<PlayerHeldItemAnchor>();
        if (networkMovement == null) networkMovement = GetComponentInParent<NetworkPlayerMovement>();
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        _networkObject = GetComponentInParent<NetworkObject>();
        _localInventory = GetComponentInParent<PlayerInventory>();
        _localHeldItemView = GetComponentInParent<PlayerHeldItemView>();
    }

    private void OnEnable()
    {
        LobbyPlayerState.AnyStateChanged += Refresh;
        if (_localInventory != null) _localInventory.InventoryChanged += Refresh;
        // KhÃƒÆ’Ã‚Â´ng gÃƒÂ¡Ã‚Â»Ã‚Âi Refresh() ngay ÃƒÂ¡Ã‚Â»Ã…Â¸ Ãƒâ€žÃ¢â‚¬ËœÃƒÆ’Ã‚Â¢y ÃƒÂ¢Ã¢â€šÂ¬Ã¢â‚¬Â chÃƒÂ¡Ã‚Â»Ã‚Â AnyStateChanged tÃƒÂ¡Ã‚Â»Ã‚Â« Spawned()
        // Ãƒâ€žÃ¢â‚¬ËœÃƒÂ¡Ã‚Â»Ã†â€™ trÃƒÆ’Ã‚Â¡nh truy cÃƒÂ¡Ã‚ÂºÃ‚Â­p [Networked] property trÃƒâ€ Ã‚Â°ÃƒÂ¡Ã‚Â»Ã¢â‚¬Âºc khi Fusion khÃƒÂ¡Ã‚Â»Ã…Â¸i tÃƒÂ¡Ã‚ÂºÃ‚Â¡o
    }

    private void OnDisable()
    {
        LobbyPlayerState.AnyStateChanged -= Refresh;
        if (_localInventory != null) _localInventory.InventoryChanged -= Refresh;
        Clear();
    }

    private bool _wasCarryingFuel;
    private void LateUpdate()
    {
        if(_visual!=null && lobbyState!=null && lobbyState.Object!=null && lobbyState.Object.IsValid && lobbyState.ToolId==3)
            EchoProtocol.Salvage.SalvageAidVisual.Apply(_visual,lobbyState.TeamToolUsesRemaining);
        bool carryingFuel = EchoProtocol.Salvage.SalvageRunState.HasSelectedCargo(gameObject)
            || (EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(gameObject) != null || EchoProtocol.Networking.AlienHuntMission.IsCarrying(gameObject));
        if (carryingFuel != _wasCarryingFuel)
        {
            _wasCarryingFuel = carryingFuel;
            Refresh();
        }
        if (_visual == null) return;
        var visual = _visual.transform;
        var offset = GetComponentInParent<PlayerCharacterPresenter>()?.ToolHeldOffset(_shownToolId) ?? Vector3.zero;
        visual.localPosition = ResolveToolPosition(_shownToolId) + (visual.parent != null
            ? visual.parent.InverseTransformVector(offset) : Vector3.zero);
    }

    private void Update()
    {
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Lobby")
        {
            if (_visual != null) Clear();
            return;
        }
        bool scannerChanged = EchoProtocol.Salvage.SalvageSite.IsActive
            && (EchoProtocol.Salvage.SalvageRunState.IsScannerOpenFor(lobbyState) && !ShouldSuppressLocalNetworkToolView(1))
                != (_shownToolId == 1);
        bool equipmentSelected = EchoProtocol.Salvage.SalvageRunState.IsEquipmentSelected(gameObject);
        bool equipmentChanged = equipmentSelected != _wasEquipmentSelected;
        _wasEquipmentSelected = equipmentSelected;
        if (lobbyState != null && lobbyState.Object != null && lobbyState.Object.IsValid
            && (equipmentChanged || scannerChanged || _shownToolId != lobbyState.ToolId || lobbyState.ToolId > 0 && _visual == null))
            Refresh();
        if (_visual != null) _visual.transform.localScale = ResolveToolScale(_shownToolId) * (GetComponentInParent<PlayerCharacterPresenter>()?.ToolHeldScale(_shownToolId) ?? 1f);
        bool pushing = IsPushing();
        if (pushing == _wasPushing)
        {
            return;
        }

        _wasPushing = pushing;
        Refresh();
    }

    private void Refresh()
    {
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Lobby")
        {
            Clear();
            return;
        }
        if (lobbyState == null) lobbyState = GetComponentInParent<LobbyPlayerState>();
        if (lobbyState == null)
        {
            Clear();
            return;
        }

        // Guard: chÃƒÂ¡Ã‚Â»Ã¢â‚¬Â° truy cÃƒÂ¡Ã‚ÂºÃ‚Â­p [Networked] property sau khi Fusion Ãƒâ€žÃ¢â‚¬ËœÃƒÆ’Ã‚Â£ gÃƒÂ¡Ã‚Â»Ã‚Âi Spawned()
        if (lobbyState.Object == null || !lobbyState.Object.IsValid)
        {
            return;
        }

        int toolId = lobbyState.CarriedCoreId.IsValid || IsPushing() || EchoProtocol.Salvage.SalvageRunState.HasSelectedCargo(gameObject)
            || (EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(gameObject) != null || EchoProtocol.Networking.AlienHuntMission.IsCarrying(gameObject)) ? 0 : lobbyState.ToolId;
        if (!EchoProtocol.Salvage.SalvageRunState.IsEquipmentSelected(gameObject) || ShouldSuppressLocalNetworkToolView(toolId))
        {
            toolId = 0;
        }
        if (EchoProtocol.Salvage.SalvageRunState.IsIntegratedScannerTool(toolId)) toolId = 0;
        if (EchoProtocol.Salvage.SalvageRunState.IsScannerOpenFor(lobbyState) && !ShouldSuppressLocalNetworkToolView(1))
            toolId = 1;
        if (toolId == _shownToolId && (toolId == 0 || _visual != null))
        {
            return;
        }

        Clear();
        _shownToolId = toolId;
        if (_shownToolId == 0)
        {
            return;
        }

        Transform anchor = _shownToolId == LobbyPlayerState.CoreStabilizerToolId
            ? (heldItemAnchor != null ? heldItemAnchor.CoreCarryAnchor : PlayerHeldItemAnchor.ResolveCoreCarryAnchor(gameObject))
            : (heldItemAnchor != null ? heldItemAnchor.RightHandAnchor : PlayerHeldItemAnchor.ResolveRightHandAnchor(gameObject));
        if (anchor == null)
        {
            return;
        }

        GameObject sourcePrefab = ResolveToolPrefab(_shownToolId);
        if (sourcePrefab != null)
        {
            // Instantiate visual an toÃƒÆ’Ã‚Â n (tuyÃƒÂ¡Ã‚Â»Ã¢â‚¬Â¡t Ãƒâ€žÃ¢â‚¬ËœÃƒÂ¡Ã‚Â»Ã¢â‚¬Ëœi khÃƒÆ’Ã‚Â´ng instantiate prefab cÃƒÆ’Ã‚Â³ NetworkObject)
            _visual = InstantiateHeldVisualSafely(sourcePrefab, anchor);
            if (_visual == null)
            {
                return;
            }

            DisableToolShadows(_visual);
            foreach (var outline in _visual.GetComponentsInChildren<QuickOutline.Outline>(true))
                outline.enabled = false;
            _visual.name = "Held_TeamTool_" + _shownToolId;
            _visual.transform.localPosition = ResolveToolPosition(_shownToolId);
            _visual.transform.localRotation = Quaternion.Euler(ResolveToolEulerAngles(_shownToolId));
            _visual.transform.localScale = ResolveToolScale(_shownToolId) * (GetComponentInParent<PlayerCharacterPresenter>()?.ToolHeldScale(_shownToolId) ?? 1f);
            if (_shownToolId == LobbyPlayerState.CoreStabilizerToolId)
                GetComponentInParent<PlayerCharacterPresenter>()?.PlaceMercenaryCoreStabilizer(_visual.transform);

            // TÃƒÂ¡Ã‚ÂºÃ‚Â¯t tÃƒÂ¡Ã‚ÂºÃ‚Â¥t cÃƒÂ¡Ã‚ÂºÃ‚Â£ collider, audio, physics, networking trÃƒÆ’Ã‚Âªn held visual Ãƒâ€žÃ¢â‚¬ËœÃƒÂ¡Ã‚Â»Ã†â€™ khÃƒÆ’Ã‚Â´ng ÃƒÂ¡Ã‚ÂºÃ‚Â£nh hÃƒâ€ Ã‚Â°ÃƒÂ¡Ã‚Â»Ã…Â¸ng gameplay
            foreach (var c in _visual.GetComponentsInChildren<Collider>(true))
                c.enabled = false;
            foreach (var audio in _visual.GetComponentsInChildren<AudioSource>(true))
                audio.enabled = false;
            foreach (var body in _visual.GetComponentsInChildren<Rigidbody>(true))
            {
                body.detectCollisions = false;
                body.isKinematic = true;
            }
            foreach (var netObj in _visual.GetComponentsInChildren<NetworkObject>(true))
                netObj.enabled = false;
            foreach (var networkBehaviour in _visual.GetComponentsInChildren<NetworkBehaviour>(true))
                networkBehaviour.enabled = false;
            foreach (var mono in _visual.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mono is not EchoProtocol.Tools.Scanner.FieldScannerScreenView &&
                    mono is not EchoProtocol.Tools.Scanner.FieldScannerAudio &&
                    mono is not TMPro.TMP_Text &&
                    mono is not UnityEngine.UI.Graphic &&
                    mono is not UnityEngine.UI.CanvasScaler)
                {
                    mono.enabled = false;
                }
            }

            if (_shownToolId == 1)
            {
                Transform childVisual = _visual.transform.Find("Visual");
                if (childVisual == null && _visual.transform.childCount > 0)
                {
                    childVisual = _visual.transform.GetChild(0);
                }
                if (childVisual != null)
                {
                    childVisual.localPosition = fieldScannerChildLocalPosition;
                    childVisual.localRotation = Quaternion.Euler(fieldScannerChildLocalEulerAngles);
                    childVisual.localScale = fieldScannerChildLocalScale;
                }
            }
            else if (_shownToolId == 3)
            {
                Transform childVisual = _visual.transform.Find("Visual");
                if (childVisual == null && _visual.transform.childCount > 0)
                {
                    childVisual = _visual.transform.GetChild(0);
                }
                if (childVisual != null)
                {
                    childVisual.localPosition = firstAidChildLocalPosition;
                    childVisual.localRotation = Quaternion.Euler(firstAidChildLocalEulerAngles);
                    childVisual.localScale = firstAidChildLocalScale;
                }
            }
            else if (_shownToolId == 4)
            {
                // Preserve native FBX imported plank aspect ratio and child transform.
                // Do not override childVisual.localScale with uniform scale as Plank4.fbx
                // requires its non-uniform node scaling (22.24, 0.55, 2.99) to be a plank instead of a cube.
            }
        }
        else
        {
            // Do NOT create a primitive cube placeholder.
            Debug.LogWarning($"[NetworkTeamToolHeldView] No visual prefab assigned or found for toolId={_shownToolId}. Skipping visual.");
        }
    }

    private GameObject ResolveToolPrefab(int toolId)
    {
        switch (toolId)
        {
            case 1:
                if (toolVisual_1 != null) return toolVisual_1;
                if (_localHeldItemView != null && _localHeldItemView.FieldScannerHeldPrefab != null) return _localHeldItemView.FieldScannerHeldPrefab;
                return Resources.Load<GameObject>("PF_FieldScanner");
            case 2:
                if (toolVisual_2 != null) return toolVisual_2;
                return Resources.Load<GameObject>("DistressBeaconClosed");
            case 3:
                if (toolVisual_3 != null) return toolVisual_3;
                return Resources.Load<GameObject>("PF_FirstAidPickup_Imported");
            case 4:
                if (toolVisual_4 != null) return toolVisual_4;
                if (_localInventory != null && _localInventory.DoorJammerDefinition != null && _localInventory.DoorJammerDefinition.TeamToolGameplayPrefab != null)
                {
                    return _localInventory.DoorJammerDefinition.TeamToolGameplayPrefab;
                }
#if UNITY_EDITOR
                var visualPlank = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Gameplay/Imported/PF_Plank_HeldVisual.prefab");
                if (visualPlank != null) return visualPlank;
#endif
                return Resources.Load<GameObject>("PF_Plank_HeldVisual")
                    ?? Resources.Load<GameObject>("Prefabs/Gameplay/Imported/PF_Plank_HeldVisual")
                    ?? toolVisual_4;
            case 6:
                return toolVisual_6;
            default:
                return null;
        }
    }

    private Vector3 ResolveToolPosition(int toolId)
    {
        switch (toolId)
        {
            case 1: return fieldScannerLocalPosition;
            case 2: return noiseMakerLocalPosition;
            case 3: return firstAidLocalPosition;
            case 4: return plankLocalPosition;
            case 6: return coreStabilizerLocalPosition;
            default: return localPosition;
        }
    }

    // Visual-only reuse of the existing serialized tool calibration; no inventory or tool activation.
    public GameObject CreateCargoDisplay(int toolId, Transform anchor)
    {
        var source = ResolveToolPrefab(toolId);
        var display = InstantiateHeldVisualSafely(source, anchor);
        if (display == null) return null;
        foreach (var collider in display.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
        foreach (var body in display.GetComponentsInChildren<Rigidbody>(true)) { body.isKinematic = true; body.detectCollisions = false; }
        foreach (var audio in display.GetComponentsInChildren<AudioSource>(true)) audio.enabled = false;
        foreach (var behaviour in display.GetComponentsInChildren<MonoBehaviour>(true)) behaviour.enabled = false;
        ApplyCargoDisplayPose(display.transform, toolId);
        DisableToolShadows(display);
        return display;
    }
    public void ApplyCargoDisplayPose(Transform display, int toolId)
    {
        var character = GetComponentInParent<PlayerCharacterPresenter>();
        display.localPosition = ResolveToolPosition(toolId) + (display.parent != null
            ? display.parent.InverseTransformVector(character?.ToolHeldOffset(toolId) ?? Vector3.zero) : Vector3.zero);
        display.localRotation = Quaternion.Euler(ResolveToolEulerAngles(toolId));
        display.localScale = ResolveToolScale(toolId) * (character?.ToolHeldScale(toolId) ?? 1f);
        var child = display.Find("Visual"); if (child == null && display.childCount > 0) child = display.GetChild(0);
        if (child != null && toolId == 1)
        { child.localPosition = fieldScannerChildLocalPosition; child.localRotation = Quaternion.Euler(fieldScannerChildLocalEulerAngles); child.localScale = fieldScannerChildLocalScale; }
        if (child != null && toolId == 3)
        { child.localPosition = firstAidChildLocalPosition; child.localRotation = Quaternion.Euler(firstAidChildLocalEulerAngles); child.localScale = firstAidChildLocalScale; }
    }

    private Vector3 ResolveToolEulerAngles(int toolId)
    {
        switch (toolId)
        {
            case 1: return fieldScannerLocalEulerAngles;
            case 2: return noiseMakerLocalEulerAngles;
            case 3: return firstAidLocalEulerAngles;
            case 4: return plankLocalEulerAngles;
            case 6: return coreStabilizerLocalEulerAngles;
            default: return localEulerAngles;
        }
    }

    private Vector3 ResolveToolScale(int toolId)
    {
        switch (toolId)
        {
            case 1: return fieldScannerLocalScale;
            case 2: return noiseMakerLocalScale;
            case 3: return firstAidLocalScale;
            case 4: return plankLocalScale;
            case 6: return coreStabilizerLocalScale;
            default: return localScale;
        }
    }

    private bool ShouldSuppressLocalNetworkToolView(int toolId)
    {
        if (toolId == 0)
        {
            return false;
        }

        if (_localHeldItemView != null && _localHeldItemView.IsShowingTeamTool)
        {
            return true;
        }

        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Lobby") return false;

        return _networkObject != null
            && _networkObject.IsValid
            && _networkObject.HasInputAuthority;
    }

    private bool IsPushing()
    {
        if (networkMovement == null) networkMovement = GetComponentInParent<NetworkPlayerMovement>();
        if (networkMovement != null && networkMovement.IsAnimationPushing)
        {
            return true;
        }

        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        return animator != null
            && animator.isActiveAndEnabled
            && animator.runtimeAnimatorController != null
            && animator.GetBool(IsPushingHash);
    }

    private static Color ResolveToolColor(int toolId)
    {
        switch (toolId)
        {
            case 1: return new Color(0.35f, 0.85f, 1f);
            case 2: return new Color(1f, 0.74f, 0.28f);
            case 3: return new Color(0.45f, 1f, 0.55f);
            case 4: return new Color(1f, 0.42f, 0.48f);
            case 6: return new Color(0.15f, 0.65f, 1f);
            default: return Color.white;
        }
    }

    private void Clear()
    {
        if (_visual != null)
        {
            Destroy(_visual);
        }

        _visual = null;
        _shownToolId = 0;
    }

    public static GameObject InstantiateHeldVisualSafely(GameObject sourcePrefab, Transform anchor)
    {
        if (sourcePrefab == null || anchor == null) return null;

        var netObj = sourcePrefab.GetComponentInChildren<Fusion.NetworkObject>(true);
        var netBeh = sourcePrefab.GetComponentInChildren<Fusion.NetworkBehaviour>(true);

        if (netObj == null && netBeh == null)
        {
            GameObject instance = Instantiate(sourcePrefab, anchor);
            DisableToolShadows(instance);
            return instance;
        }

        Debug.LogWarning($"[NetworkTeamToolHeldView] Prefab '{sourcePrefab.name}' contains Fusion NetworkObject/NetworkBehaviour! Creating a sanitized visual-only clone to prevent native crash.");

        GameObject visualContainer = new GameObject(sourcePrefab.name + "_VisualClone");
        visualContainer.transform.SetParent(anchor, false);
        visualContainer.transform.localPosition = Vector3.zero;
        visualContainer.transform.localRotation = Quaternion.identity;
        visualContainer.transform.localScale = sourcePrefab.transform.localScale;

        CopyVisualHierarchySafely(sourcePrefab.transform, visualContainer.transform);
        DisableToolShadows(visualContainer);
        return visualContainer;
    }

    public static void DisableToolShadows(GameObject root)
    {
        if (root == null)
        {
            return;
        }

        foreach (var outline in root.GetComponentsInChildren<QuickOutline.Outline>(true))
            outline.enabled = false;
        foreach (var highlight in root.GetComponentsInChildren<EchoProtocol.Visuals.ObjectiveGlowHighlight>(true))
            highlight.enabled = false;

        Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);

        for (int i = 0; i < renderers.Length; i++)
        {
            Renderer renderer = renderers[i];
            if (renderer == null)
            {
                continue;
            }
            // A visual-only clone has no Outline component, but may have copied its
            // appended materials from an already highlighted world pickup.
            renderer.sharedMaterials = System.Array.FindAll(renderer.sharedMaterials,
                material => material == null || (!material.name.StartsWith("OutlineMask")
                    && !material.name.StartsWith("OutlineFill")));

            HeldVisualShadowOverride.SetActive(renderer, true);
        }
    }

    public static void CopyVisualHierarchySafely(Transform source, Transform target)
    {
        if (source.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
        {
            var targetMf = target.gameObject.AddComponent<MeshFilter>();
            targetMf.sharedMesh = mf.sharedMesh;
        }

        if (source.TryGetComponent<MeshRenderer>(out var mr))
        {
            var targetMr = target.gameObject.AddComponent<MeshRenderer>();
            targetMr.sharedMaterials = mr.sharedMaterials;
            targetMr.shadowCastingMode = ShadowCastingMode.Off;
            targetMr.receiveShadows = false;
            targetMr.enabled = mr.enabled;
        }

        if (source.TryGetComponent<SkinnedMeshRenderer>(out var smr))
        {
            var targetSmr = target.gameObject.AddComponent<SkinnedMeshRenderer>();
            targetSmr.sharedMesh = smr.sharedMesh;
            targetSmr.sharedMaterials = smr.sharedMaterials;
            targetSmr.shadowCastingMode = ShadowCastingMode.Off;
            targetSmr.receiveShadows = false;
            targetSmr.enabled = smr.enabled;
        }

        for (int i = 0; i < source.childCount; i++)
        {
            Transform child = source.GetChild(i);
            if (child.GetComponentsInChildren<Renderer>(true).Length == 0)
            {
                continue;
            }

            GameObject childObj = new GameObject(child.name);
            childObj.transform.SetParent(target, false);
            childObj.transform.localPosition = child.localPosition;
            childObj.transform.localRotation = child.localRotation;
            childObj.transform.localScale = child.localScale;

            CopyVisualHierarchySafely(child, childObj.transform);
        }
    }
}



