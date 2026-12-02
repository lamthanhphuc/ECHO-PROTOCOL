using EchoProtocol.Networking;
using UnityEngine;

[DisallowMultipleComponent, DefaultExecutionOrder(100)]
public sealed class PlayerHeldItemView : MonoBehaviour
{
    [SerializeField] private PlayerInventory inventory;
    [SerializeField] private PlayerEnergyCoreCarrier coreCarrier;
    [SerializeField] private PlayerHeldItemAnchor heldItemAnchor;
    [SerializeField] private LobbyPlayerState lobbyState;
    [SerializeField] private NetworkPlayerMovement networkMovement;
    [SerializeField] private Animator animator;
    [SerializeField] private Vector3 energyCoreLocalPosition = Vector3.zero;
    [SerializeField] private Vector3 energyCoreLocalEulerAngles = Vector3.zero;
    [SerializeField] private Vector3 energyCoreLocalScale = new Vector3(25f, 25f, 25f);
    [SerializeField] private Vector3 energyCoreChildLocalPosition = new Vector3(-0.00031f, -0.00033f, 0.00399f);
    [SerializeField] private Vector3 energyCoreChildLocalEulerAngles = new Vector3(91.715f, -50f, -61f);
    [SerializeField] private Vector3 energyCoreChildLocalScale = new Vector3(1.15f, 1.15f, 1.15f);
    [SerializeField] private Vector3 teamToolLocalPosition = new Vector3(0.04f, 0.18f, 0.11f);
    [SerializeField] private Vector3 teamToolLocalEulerAngles = new Vector3(12f, 88f, -18f);
    [SerializeField] private Vector3 teamToolLocalScale = new Vector3(0.45f, 0.45f, 0.45f);
    [SerializeField] private Vector3 fieldScannerLocalPosition = new Vector3(-0.003f, 0.291f, 0.118f);
    [SerializeField] private Vector3 fieldScannerLocalEulerAngles = new Vector3(184.192f, 99.672f, -5.550995f);
    [SerializeField] private Vector3 fieldScannerLocalScale = new Vector3(3f, 3f, 3f);
    [SerializeField] private Vector3 fieldScannerChildLocalPosition = new Vector3(0f, 0.04f, 0f);
    [SerializeField] private Vector3 fieldScannerChildLocalEulerAngles = Vector3.zero;
    [SerializeField] private Vector3 fieldScannerChildLocalScale = Vector3.one;
    [SerializeField] private GameObject fieldScannerHeldPrefab;
    [SerializeField] private Vector3 firstAidLocalPosition = new Vector3(0.035f, 0.16f, 0.14f);
    [SerializeField] private Vector3 firstAidLocalEulerAngles = new Vector3(8f, 92f, 170f);
    [SerializeField] private Vector3 firstAidLocalScale = new Vector3(0.15f, 0.15f, 0.3f);
    [SerializeField] private Vector3 firstAidChildLocalPosition = Vector3.zero;
    [SerializeField] private Vector3 firstAidChildLocalEulerAngles = Vector3.zero;
    [SerializeField] private Vector3 firstAidChildLocalScale = Vector3.one;
    [SerializeField] private Vector3 noiseMakerLocalPosition = new Vector3(0.018f, 0.16f, 0.02f);
    [SerializeField] private Vector3 noiseMakerLocalEulerAngles = new Vector3(6.176f, 93.2f, 94.562f);
    [SerializeField] private Vector3 noiseMakerLocalScale = new Vector3(0.7f, 0.7f, 0.7f);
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

    private GameObject _currentVisual;
    private InventoryItemDefinition _currentItem;
    private bool _wasPushing;
    private static readonly int IsPushingHash = Animator.StringToHash("IsPushing");

    public bool IsShowingTeamTool => _currentVisual != null
        && _currentItem != null
        && _currentItem.ItemType == InventoryItemType.TeamTool;

    public GameObject FieldScannerHeldPrefab => fieldScannerHeldPrefab;

    private void Awake()
    {
        if (inventory == null) inventory = GetComponentInParent<PlayerInventory>();
        if (coreCarrier == null) coreCarrier = GetComponentInParent<PlayerEnergyCoreCarrier>();
        if (heldItemAnchor == null) heldItemAnchor = GetComponentInParent<PlayerHeldItemAnchor>();
        if (lobbyState == null) lobbyState = GetComponentInParent<LobbyPlayerState>();
        if (networkMovement == null) networkMovement = GetComponentInParent<NetworkPlayerMovement>();
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        if (heldItemAnchor == null) heldItemAnchor = gameObject.AddComponent<PlayerHeldItemAnchor>();
    }

    private void OnEnable()
    {
        if (inventory != null) inventory.InventoryChanged += RefreshVisual;
        if (coreCarrier != null) coreCarrier.CarryStateChanged += HandleCarryStateChanged;
        LobbyPlayerState.AnyStateChanged += RefreshVisual;
        RefreshVisual();
    }

    private int CurrentVisualToolId => _currentItem == null ? 0 :
        IsItem(_currentItem, "core_stabilizer", "stabilizer") ? LobbyPlayerState.CoreStabilizerToolId :
        IsItem(_currentItem, "noise", "beacon") ? 2 :
        IsItem(_currentItem, "first_aid", "first aid") ? 3 :
        IsItem(_currentItem, "scan", "fieldscanner", "scanner") ? 1 : 0;
    private Vector3 _heldVisualBaseScale;
    private Vector3 _heldVisualBasePosition;
    private bool _wasCarryingFuel;
    private bool _wasEquipmentSelected;
    private InventoryItemDefinition _salvageScannerDefinition;
    private void LateUpdate()
    {
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Lobby")
        {
            if (_currentVisual != null) ClearVisual();
            return;
        }
        bool carryingFuel = (EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(gameObject) != null || EchoProtocol.Networking.AlienHuntMission.IsCarrying(gameObject));
        bool scannerChanged = EchoProtocol.Salvage.SalvageSite.IsActive
            && EchoProtocol.Salvage.SalvageRunState.IsScannerOpenFor(lobbyState) != (CurrentVisualToolId == 1);
        bool equipmentSelected = EchoProtocol.Salvage.SalvageRunState.IsEquipmentSelected(gameObject);
        if (carryingFuel != _wasCarryingFuel || scannerChanged || equipmentSelected != _wasEquipmentSelected)
        {
            _wasCarryingFuel = carryingFuel;
            _wasEquipmentSelected = equipmentSelected;
            RefreshVisual();
        }
        if (_currentVisual == null) RefreshVisual();
        if (_currentVisual == null) return;
        var aidState=GetComponentInParent<EchoProtocol.Networking.LobbyPlayerState>();
        if(aidState!=null && aidState.Object!=null && aidState.Object.IsValid && aidState.ToolId==3)
            EchoProtocol.Salvage.SalvageAidVisual.Apply(_currentVisual,aidState.TeamToolUsesRemaining);
        var character = GetComponentInParent<PlayerCharacterPresenter>();
        var visual = _currentVisual.transform;
        visual.localScale = _heldVisualBaseScale * (_currentItem?.ItemType == InventoryItemType.EnergyCore
            ? character?.TwoHandHeldScale ?? 1f : character?.ToolHeldScale(CurrentVisualToolId) ?? 1f);
        visual.localPosition = _heldVisualBasePosition + (visual.parent != null
            ? visual.parent.InverseTransformVector(character?.ToolHeldOffset(CurrentVisualToolId) ?? Vector3.zero) : Vector3.zero);
    }
    private void Update()
    {
        bool pushing = IsPushing();
        if (pushing == _wasPushing)
        {
            return;
        }

        _wasPushing = pushing;
        RefreshVisual();
    }

    private void OnDisable()
    {
        if (inventory != null) inventory.InventoryChanged -= RefreshVisual;
        if (coreCarrier != null) coreCarrier.CarryStateChanged -= HandleCarryStateChanged;
        LobbyPlayerState.AnyStateChanged -= RefreshVisual;
    }

    private void HandleCarryStateChanged(PlayerEnergyCoreCarrier carrier)
    {
        RefreshVisual();
    }

    private void RefreshVisual()
    {
        InventoryItemDefinition desiredItem = ResolveDesiredHeldItem();
        if (desiredItem == _currentItem && (desiredItem == null || _currentVisual != null))
        {
            return;
        }

        ClearVisual();
        _currentItem = desiredItem;

        if (_currentItem == null || _currentItem.WorldPrefab == null)
        {
            return;
        }

        // Trong phiÃƒÆ’Ã‚Âªn multiplayer Fusion, vÃƒÂ¡Ã‚Â»Ã¢â‚¬Âºi remote players: Energy Core lÃƒÆ’Ã‚Â  NetworkObject
        // tÃƒÂ¡Ã‚Â»Ã‚Â± bÃƒÆ’Ã‚Â¡m vÃƒÆ’Ã‚Â o PlayerHeldItemAnchor.ResolveCoreCarryAnchor trÃƒÆ’Ã‚Âªn thÃƒÂ¡Ã‚ÂºÃ‚Â¿ giÃƒÂ¡Ã‚Â»Ã¢â‚¬Âºi.
        // VÃƒÂ¡Ã‚Â»Ã¢â‚¬Âºi local player (HasInputAuthority): cÃƒÂ¡Ã‚ÂºÃ‚Â§n spawn visual first-person riÃƒÆ’Ã‚Âªng.
        if (_currentItem.ItemType == InventoryItemType.EnergyCore && IsActiveFusionSession())
        {
            var netObj = GetComponentInParent<Fusion.NetworkObject>();
            bool isLocalPlayer = netObj != null && netObj.HasInputAuthority;
            if (!isLocalPlayer)
            {
                return; // remote player ÃƒÂ¢Ã¢â€šÂ¬Ã¢â‚¬Â NetworkPickupItem handles world rendering
            }
        }

        // Complete Team Tool prefabs own both their held visual and gameplay lifecycle.
        // PlayerTeamToolController renders these so the generic held-item view must not
        // instantiate the pickup prefab a second time.
        // If PlayerTeamToolController is present, it renders them; otherwise PlayerHeldItemView renders them.
        if (_currentItem.ItemType == InventoryItemType.TeamTool
            && _currentItem.TeamToolGameplayPrefab != null
            && !EchoProtocol.Salvage.SalvageRunState.IsIntegratedScannerTool(CurrentVisualToolId)
            && GetComponentInParent<PlayerTeamToolController>() != null)
        {
            return;
        }

        Transform anchor = ResolveAnchor(_currentItem);
        if (anchor == null)
        {
            return;
        }

        GameObject prefabToSpawn = _currentItem.WorldPrefab;
        if (_currentItem.TeamToolGameplayPrefab != null)
        {
            prefabToSpawn = _currentItem.TeamToolGameplayPrefab;
        }

        if (IsItem(_currentItem, "scan", "fieldscanner", "scanner"))
        {
            if (fieldScannerHeldPrefab != null)
            {
                prefabToSpawn = fieldScannerHeldPrefab;
            }
            else
            {
                var loaded = Resources.Load<GameObject>("PF_FieldScanner")
                    ?? Resources.Load<GameObject>("Prefabs/Tools/PF_FieldScanner");
                if (loaded != null)
                {
                    prefabToSpawn = loaded;
                }
            }
        }

        if (IsItem(_currentItem, "plank", "jammer"))
        {
#if UNITY_EDITOR
            var visualPlank = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/Gameplay/Imported/PF_Plank_HeldVisual.prefab");
            if (visualPlank != null) prefabToSpawn = visualPlank;
#endif
            if (prefabToSpawn == null || prefabToSpawn.GetComponentInChildren<Fusion.NetworkObject>(true) != null)
            {
                prefabToSpawn = Resources.Load<GameObject>("PF_Plank_HeldVisual")
                    ?? Resources.Load<GameObject>("Prefabs/Gameplay/Imported/PF_Plank_HeldVisual")
                    ?? _currentItem.TeamToolGameplayPrefab;
            }
        }

        if (prefabToSpawn == null)
        {
            return;
        }

        _currentVisual = NetworkTeamToolHeldView.InstantiateHeldVisualSafely(prefabToSpawn, anchor);
        if (_currentVisual == null)
        {
            return;
        }

        if (_currentItem.ItemType == InventoryItemType.TeamTool)
        {
            NetworkTeamToolHeldView.DisableToolShadows(_currentVisual);
        }

        _currentVisual.name = "Held_" + _currentItem.ItemId;
        ApplyLocalPose(_currentVisual.transform, _currentItem);
        if (CurrentVisualToolId == LobbyPlayerState.CoreStabilizerToolId)
            GetComponentInParent<PlayerCharacterPresenter>()?.PlaceMercenaryCoreStabilizer(_currentVisual.transform);
        _heldVisualBaseScale = _currentVisual.transform.localScale;
        _heldVisualBasePosition = _currentVisual.transform.localPosition;
        _currentVisual.transform.localScale = _heldVisualBaseScale * (GetComponentInParent<PlayerCharacterPresenter>()?.ToolHeldScale(CurrentVisualToolId) ?? 1f);
        StripWorldGameplayComponents(_currentVisual);

        bool isHoldingScanner = IsItem(_currentItem, "scan", "fieldscanner", "scanner");
        EchoProtocol.UI.HUD.HUDFieldScanner.EnsureInstance()?.SetVisible(isHoldingScanner);
    }

    private InventoryItemDefinition ResolveDesiredHeldItem()
    {
        if (EchoProtocol.Salvage.SalvageRunState.IsScannerOpenFor(lobbyState))
            return _salvageScannerDefinition ??= Resources.Load<InventoryItemDefinition>("SO_FieldScanner_ItemDefinition");
        if (EchoProtocol.Salvage.SalvageRunState.HasSelectedCargo(gameObject)) return null;
        if (!EchoProtocol.Salvage.SalvageRunState.IsEquipmentSelected(gameObject)) return null;
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Lobby") return null;
        if ((EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(gameObject) != null || EchoProtocol.Networking.AlienHuntMission.IsCarrying(gameObject))) return null;
        if (IsPushing())
        {
            return null;
        }

        if (lobbyState != null
            && lobbyState.Object != null
            && lobbyState.Object.IsValid
            && lobbyState.CarriedCoreId.IsValid)
        {
            return null;
        }

        if (coreCarrier != null && coreCarrier.IsCarrying && coreCarrier.CarriedCoreItem != null)
        {
            return coreCarrier.CarriedCoreItem;
        }

        var equipped = inventory != null ? inventory.TeamToolSlot : null;
        return EchoProtocol.Salvage.SalvageRunState.IsIntegratedScannerTool(PlayerInventory.ResolveToolId(equipped))
            ? null : equipped;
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

    private void ApplyLocalPose(Transform visual, InventoryItemDefinition item)
    {
        Vector3 baseScale = item != null && item.WorldPrefab != null
            ? item.WorldPrefab.transform.localScale
            : Vector3.one;

        if (item != null && item.ItemType == InventoryItemType.EnergyCore)
        {
            visual.localPosition = energyCoreLocalPosition;
            visual.localRotation = Quaternion.Euler(energyCoreLocalEulerAngles);
            visual.localScale = energyCoreLocalScale;

            Transform childVisual = visual.Find("Visual");
            if (childVisual == null && visual.childCount > 0)
            {
                childVisual = visual.GetChild(0);
            }
            if (childVisual != null)
            {
                childVisual.localPosition = energyCoreChildLocalPosition;
                childVisual.localRotation = Quaternion.Euler(energyCoreChildLocalEulerAngles);
                childVisual.localScale = energyCoreChildLocalScale;
            }
            return;
        }

        if (IsItem(item, "first_aid", "first aid"))
        {
            visual.localPosition = firstAidLocalPosition;
            visual.localRotation = Quaternion.Euler(firstAidLocalEulerAngles);
            visual.localScale = firstAidLocalScale;

            Transform childVisual = visual.Find("Visual");
            if (childVisual == null && visual.childCount > 0)
            {
                childVisual = visual.GetChild(0);
            }
            if (childVisual != null)
            {
                childVisual.localPosition = firstAidChildLocalPosition;
                childVisual.localRotation = Quaternion.Euler(firstAidChildLocalEulerAngles);
                childVisual.localScale = firstAidChildLocalScale;
            }
            return;
        }

        if (IsItem(item, "scan", "fieldscanner", "scanner"))
        {
            visual.localPosition = fieldScannerLocalPosition;
            visual.localRotation = Quaternion.Euler(fieldScannerLocalEulerAngles);
            visual.localScale = fieldScannerLocalScale;

            Transform childVisual = visual.Find("Visual");
            if (childVisual == null && visual.childCount > 0)
            {
                childVisual = visual.GetChild(0);
            }
            if (childVisual != null)
            {
                childVisual.localPosition = fieldScannerChildLocalPosition;
                childVisual.localRotation = Quaternion.Euler(fieldScannerChildLocalEulerAngles);
                childVisual.localScale = fieldScannerChildLocalScale;
            }
            return;
        }

        if (IsItem(item, "noise", "beacon"))
        {
            visual.localPosition = noiseMakerLocalPosition;
            visual.localRotation = Quaternion.Euler(noiseMakerLocalEulerAngles);
            visual.localScale = noiseMakerLocalScale;
            return;
        }

        if (IsItem(item, "plank", "jammer"))
        {
            visual.localPosition = plankLocalPosition;
            visual.localRotation = Quaternion.Euler(plankLocalEulerAngles);
            visual.localScale = plankLocalScale;
            return;
        }

        if (IsItem(item, "stabilizer", "core_stabilizer"))
        {
            visual.localPosition = coreStabilizerLocalPosition;
            visual.localRotation = Quaternion.Euler(coreStabilizerLocalEulerAngles);
            visual.localScale = coreStabilizerLocalScale;
            return;
        }

        visual.localPosition = teamToolLocalPosition;
        visual.localRotation = Quaternion.Euler(teamToolLocalEulerAngles);
        visual.localScale = baseScale;
    }

    private static bool IsItem(InventoryItemDefinition item, params string[] tokens)
    {
        if (item == null || tokens == null)
        {
            return false;
        }

        string itemId = item.ItemId.ToLowerInvariant();
        string displayName = item.DisplayName.ToLowerInvariant();
        for (int i = 0; i < tokens.Length; i++)
        {
            string token = tokens[i];
            if (!string.IsNullOrEmpty(token) && (itemId.Contains(token) || displayName.Contains(token)))
            {
                return true;
            }
        }

        return false;
    }

    private Transform ResolveAnchor(InventoryItemDefinition item)
    {
        if (heldItemAnchor == null)
        {
            heldItemAnchor = GetComponentInParent<PlayerHeldItemAnchor>();
        }

        if (heldItemAnchor == null)
        {
            heldItemAnchor = gameObject.AddComponent<PlayerHeldItemAnchor>();
        }

        return item != null
            && (item.ItemType == InventoryItemType.EnergyCore || IsItem(item, "core_stabilizer", "stabilizer"))
            ? heldItemAnchor.CoreCarryAnchor
            : heldItemAnchor.RightHandAnchor;
    }

    private void StripWorldGameplayComponents(GameObject visualRoot)
    {
        if (visualRoot == null) return;

        foreach (Collider collider in visualRoot.GetComponentsInChildren<Collider>(true))
        {
            collider.enabled = false;
        }

        foreach (Rigidbody body in visualRoot.GetComponentsInChildren<Rigidbody>(true))
        {
            body.detectCollisions = false;
            body.isKinematic = true;
        }

        foreach (var netObj in visualRoot.GetComponentsInChildren<Fusion.NetworkObject>(true))
        {
            netObj.enabled = false;
        }

        foreach (var netBehaviour in visualRoot.GetComponentsInChildren<Fusion.NetworkBehaviour>(true))
        {
            netBehaviour.enabled = false;
        }

        foreach (MonoBehaviour behaviour in visualRoot.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (behaviour is EchoProtocol.Tools.Scanner.FieldScannerScreenView ||
                behaviour is EchoProtocol.Tools.Scanner.FieldScannerAudio ||
                behaviour is TMPro.TMP_Text ||
                behaviour is UnityEngine.UI.Graphic ||
                behaviour is UnityEngine.UI.CanvasScaler)
            {
                behaviour.enabled = true;
                continue;
            }

            if (behaviour is EchoProtocol.Tools.Scanner.NetworkToolPickup ||
                behaviour.GetType().Name.Contains("Pickup") ||
                behaviour.GetType().Name.Contains("Interactable"))
            {
                behaviour.enabled = false;
            }
        }
    }

    private void ClearVisual()
    {
        if (_currentVisual != null)
        {
            Destroy(_currentVisual);
        }

        _currentVisual = null;
        _currentItem = null;
        EchoProtocol.UI.HUD.HUDFieldScanner.Instance?.SetVisible(false);
    }

    private bool IsActiveFusionSession()
    {
        var netObj = GetComponentInParent<Fusion.NetworkObject>();
        return netObj != null
            && netObj.IsValid
            && netObj.Runner != null
            && netObj.Runner.IsRunning;
    }
}



