using EchoProtocol.Networking;
using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(PlayerInventory))]
public sealed class PlayerTeamToolController : MonoBehaviour
{
    [SerializeField] private PlayerInventory inventory;
    [SerializeField] private Transform handSocket;
    [SerializeField] private Transform aimOrigin;
    [SerializeField] private NetworkPlayerMovement networkMovement;
    [SerializeField] private Animator animator;
    [SerializeField] private Key fallbackUseKey = Key.Q;
    [SerializeField] private Vector3 heldLocalPosition = new Vector3(0.04f, 0.01f, 0.11f);
    [SerializeField] private Vector3 heldLocalEulerAngles = new Vector3(12f, 88f, -18f);

    private InventoryItemDefinition equippedDefinition;
    private GameObject equippedObject;
    private ITeamToolGameplay equippedTool;
    private bool _wasPushing;
    private static readonly int IsPushingHash = Animator.StringToHash("IsPushing");

    private void Awake()
    {
        if (inventory == null) inventory = GetComponent<PlayerInventory>();
        if (aimOrigin == null && Camera.main != null) aimOrigin = Camera.main.transform;
        if (networkMovement == null) networkMovement = GetComponent<NetworkPlayerMovement>();
        if (animator == null) animator = GetComponentInChildren<Animator>(true);
        PlayerHeldItemAnchor heldItemAnchor = GetComponent<PlayerHeldItemAnchor>();
        if (heldItemAnchor != null) handSocket = heldItemAnchor.RightHandAnchor;
        if (handSocket == null) handSocket = transform;
    }

    private void OnEnable()
    {
        if (inventory != null) inventory.InventoryChanged += RefreshEquippedTool;
        RefreshEquippedTool();
    }

    private void OnDisable()
    {
        if (inventory != null) inventory.InventoryChanged -= RefreshEquippedTool;
        ClearEquippedTool();
    }

    private void Update()
    {
        if (EchoProtocol.Salvage.SalvageSite.IsActive && equippedDefinition != null
            && EchoProtocol.Salvage.SalvageRunState.IsIntegratedScannerTool(PlayerInventory.ResolveToolId(equippedDefinition)))
            ClearEquippedTool();
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Lobby")
        {
            if (equippedObject != null) ClearEquippedTool();
            return;
        }
        bool pushing = IsHandsOccupied();
        if (pushing != _wasPushing || EchoProtocol.Salvage.SalvageSite.IsActive)
        {
            _wasPushing = pushing;
            ApplyPushVisibility(pushing);
        }

        if (PlayerInteractionControlLock.IsGameplayInputBlocked(gameObject)) return;
        if (fallbackUseKey != Key.Q && !pushing && Keyboard.current != null && Keyboard.current[fallbackUseKey].wasPressedThisFrame)
        {
            UseEquippedTool();
        }
    }

    public bool UseEquippedTool()
    {
        if (NetworkPlayerFlashlight.IsResonating(gameObject)) return false;
        return inventory != null
            && !inventory.IsTeamToolLocked
            && EchoProtocol.Salvage.SalvageRunState.AllowsToolUse(gameObject)
            && !IsPushing()
            && (EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(gameObject) == null && !EchoProtocol.Networking.AlienHuntMission.IsCarrying(gameObject))
            && equippedTool != null
            && equippedTool.TryUse();
    }

    public void RefreshEquippedTool()
    {
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().name == "Lobby")
        {
            ClearEquippedTool();
            return;
        }
        InventoryItemDefinition definition = inventory != null ? inventory.TeamToolSlot : null;
        if (definition == equippedDefinition && equippedObject != null) return;
        ClearEquippedTool();

        if (definition == null || definition.TeamToolGameplayPrefab == null
            || EchoProtocol.Salvage.SalvageRunState.IsIntegratedScannerTool(PlayerInventory.ResolveToolId(definition))) return;
        equippedDefinition = definition;
        PlayerHeldItemAnchor anchor = GetComponent<PlayerHeldItemAnchor>();
        Transform socket = definition.ItemId == "core_stabilizer" && anchor != null
            ? anchor.CoreCarryAnchor
            : handSocket;
        equippedObject = Instantiate(definition.TeamToolGameplayPrefab, socket, false);
        NetworkTeamToolHeldView.DisableToolShadows(equippedObject);
        equippedObject.name = definition.TeamToolGameplayPrefab.name;
        equippedObject.transform.localPosition = definition.ItemId == "core_stabilizer" ? Vector3.zero : heldLocalPosition;
        equippedObject.transform.localRotation = Quaternion.Euler(definition.ItemId == "core_stabilizer" ? new Vector3(0f, 90f, 0f) : heldLocalEulerAngles);
        if (definition.ItemId == "core_stabilizer")
            GetComponent<PlayerCharacterPresenter>()?.PlaceMercenaryCoreStabilizer(equippedObject.transform);
        equippedTool = FindGameplay(equippedObject);
        equippedTool?.Equip(gameObject, aimOrigin != null ? aimOrigin : transform);
        ApplyPushVisibility(IsHandsOccupied());
    }

    private void ClearEquippedTool()
    {
        equippedTool?.Unequip();
        if (equippedObject != null) Destroy(equippedObject);
        equippedObject = null;
        equippedTool = null;
        equippedDefinition = null;
    }

    private void ApplyPushVisibility(bool handsOccupied)
    {
        if (equippedObject != null)
        {
            bool visible = !handsOccupied && EchoProtocol.Salvage.SalvageRunState.IsEquipmentSelected(gameObject);
            if (equippedObject.activeSelf != visible) equippedObject.SetActive(visible);
        }
    }

    private bool IsHandsOccupied() =>
        IsPushing() || EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(gameObject) != null
        || EchoProtocol.Networking.AlienHuntMission.IsCarrying(gameObject);

    private bool IsPushing()
    {
        if (networkMovement == null) networkMovement = GetComponent<NetworkPlayerMovement>();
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

    private static ITeamToolGameplay FindGameplay(GameObject root)
    {
        MonoBehaviour[] behaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
        foreach (MonoBehaviour behaviour in behaviours)
        {
            if (behaviour is ITeamToolGameplay gameplay) return gameplay;
        }
        return null;
    }
}
