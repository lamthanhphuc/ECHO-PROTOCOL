using System;
using EchoProtocol.Diagnostics;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Authority;
using Fusion;
using QuickOutline;
using UnityEngine;
using UnityEngine.Rendering;

namespace EchoProtocol.Tools.Scanner
{
    /// <summary>
    /// Network-synced world pickup for handheld tools (e.g. Field Scanner).
    /// Inherits from NetworkInteractable for authoritative server validation,
    /// and implements IInteractable for local prompt display and interaction.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class NetworkToolPickup : NetworkInteractable, IInteractable, IAfterHostMigration
    {
        public override float InteractionDistance => NetworkMatchState.RemoteGameplayValue(
            NetworkMatchState.RemoteGameplayPresentation.ToolPickupDistance, base.InteractionDistance);
        private const float MaxOutlineVisibleDistance = 20f;

        public static event Action<NetworkToolPickup, PlayerRef> ToolPickedUp;

        [Header("Tool Configuration")]
        [SerializeField] private InventoryItemDefinition _toolItemDefinition;
        [SerializeField, Min(1)] private int _toolId = 1;
        [SerializeField] private string _pickupPrompt = "Nhặt Field Scanner [E]";

        [Header("Components")]
        [SerializeField] private Collider _pickupCollider;
        [SerializeField] private Renderer _visualRenderer;

        private Outline _outline;

        private static readonly Color TeamToolOutlineColor =
            new Color(1f, 0.05f, 0.05f, 1f);

        [Networked, OnChangedRender(nameof(OnReplicatedStateChanged))]
        private NetworkBool _isPickedUp { get; set; }

        [Networked, OnChangedRender(nameof(ApplyReplicatedPose))]
        public Vector3 WorldPosition { get; private set; }

        [Networked, OnChangedRender(nameof(ApplyReplicatedPose))]
        public Quaternion WorldRotation { get; private set; }

        [Networked]
        public int RemainingUses { get; private set; }

        private bool _localPickedUp;
        private bool _phase8SceneSourceRegistered;
        public InventoryItemDefinition ToolItemDefinition => _toolItemDefinition;
        public int ToolId => _toolId;

        public bool IsPickedUp
        {
            get
            {
                if (Runner == null || Object == null || !Object.IsValid)
                {
                    return _localPickedUp;
                }
                return _isPickedUp;
            }
            set
            {
                _localPickedUp = value;
                if (Runner != null && Object != null && Object.IsValid && Object.HasStateAuthority)
                {
                    _isPickedUp = value;
                }
            }
        }

        public override string InteractionPrompt =>
            EchoProtocol.Settings.GameLanguage.Choose("Nhặt ", "Pick Up ")
            + EchoProtocol.Settings.GameLanguage.TeamToolName(_toolId);
        string IInteractable.InteractionPrompt => InteractionPrompt;

        private void Awake() => ConfigurePassThroughCollider();

        private void ConfigurePassThroughCollider()
        {
            if (_toolId != LobbyPlayerState.CoreStabilizerToolId) return;
            // Keep the pickup collider queryable by interaction casts, without blocking movement.
            foreach (var collider in GetComponentsInChildren<Collider>(true))
            {
                if (collider is MeshCollider mesh && !mesh.convex)
                {
                    mesh.enabled = false;
                    continue;
                }
                collider.isTrigger = true;
            }
        }

        private void Reset()
        {
            _pickupCollider = GetComponent<Collider>();
            _visualRenderer = GetComponentInChildren<Renderer>();
            ConfigureWorldPickupShadows();
        }

        public override void Spawned()
        {
            if (Object.HasStateAuthority && !global::EchoProtocol.Networking.NetworkBootstrap.IsHostMigrationResumeActive)
            {
                _isPickedUp = false;
                _localPickedUp = false;
                WorldPosition = transform.position;
                WorldRotation = transform.rotation;
                if (RemainingUses <= 0 &&
                    (_toolId == LobbyPlayerState.NoiseMakerToolId ||
                     _toolId == LobbyPlayerState.DoorJammerToolId))
                    RemainingUses = LobbyPlayerState.ConfiguredMultiUseTeamToolUses;
            }
            else
            {
                _localPickedUp = _isPickedUp;
            }

            EnsureOutline();
            ApplyReplicatedPose();
            ConfigureWorldPickupShadows();
            OnReplicatedStateChanged();
            TryRegisterPhase8SceneSpawn();
        }

        public void SetRemainingUsesAuthoritative(int remainingUses)
        {
            if (Object == null ||
                !Object.IsValid ||
                !Object.HasStateAuthority)
            {
                return;
            }

            RemainingUses =
                _toolId == LobbyPlayerState.NoiseMakerToolId ||
                _toolId == LobbyPlayerState.DoorJammerToolId
                    ? Mathf.Clamp(
                        remainingUses,
                        1,
                        LobbyPlayerState.MultiUseTeamToolUses)
                    : 0;
        }

        public void AfterHostMigration()
        {
            // CopyStateFrom restores replicated values. Reapply only
            // local pose/cache/visibility after the migration completes.
            ApplyReplicatedPose();
            OnReplicatedStateChanged();
        }

        private void EnsureOutline()
        {
            if (_outline == null)
            {
                _outline = GetComponent<Outline>();

                if (_outline == null)
                {
                    _outline = gameObject.AddComponent<Outline>();
                }
            }

            _outline.OutlineMode = Outline.Mode.OutlineVisible;
            _outline.OutlineColor = TeamToolOutlineColor;
            _outline.OutlineWidth = 4f;
            _outline.UpdateMaterialProperties();
        }

        private void ConfigureWorldPickupShadows()
        {
            Renderer[] renderers = GetComponentsInChildren<Renderer>(true);

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer renderer = renderers[i];
                if (renderer == null) continue;

                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
            }
        }

        private void ApplyReplicatedPose()
        {
            if (WorldPosition != Vector3.zero)
            {
                transform.SetPositionAndRotation(WorldPosition, WorldRotation);
            }
        }

        private void OnReplicatedStateChanged()
        {
            ConfigurePassThroughCollider();
            ConfigureWorldPickupShadows();

            if (Runner != null && Object != null && Object.IsValid)
            {
                _localPickedUp = _isPickedUp;
            }

            bool visible = !IsPickedUp;

            if (_pickupCollider == null)
            {
                _pickupCollider = GetComponent<Collider>();
            }
            if (_pickupCollider != null)
            {
                _pickupCollider.enabled = visible;
            }

            if (_visualRenderer == null)
            {
                _visualRenderer = GetComponentInChildren<Renderer>();
            }
            if (_visualRenderer != null)
            {
                _visualRenderer.enabled = visible;
            }

            // Also toggle child visuals
            for (int i = 0; i < transform.childCount; i++)
            {
                transform.GetChild(i).gameObject.SetActive(visible);
            }

            EnsureOutline();
            RefreshOutlineVisibility();
        }

        private void Update()
        {
            RefreshOutlineVisibility();
        }

        private void RefreshOutlineVisibility()
        {
            EnsureOutline();

            Camera viewer = Camera.main;
            if (IsPickedUp || viewer == null)
            {
                _outline.enabled = false;
                return;
            }

            float maxDistanceSqr =
                MaxOutlineVisibleDistance
                * MaxOutlineVisibleDistance;

            _outline.enabled =
                (viewer.transform.position - transform.position)
                .sqrMagnitude <= maxDistanceSqr;
        }

        // ==========================================
        // NETWORK INTERACTION VALIDATION (HOST)
        // ==========================================

        protected override InteractionValidationResult ValidateCurrentState(in InteractionContext context)
        {
            if (IsPickedUp || EchoProtocol.Salvage.SalvageRunState.IsIntegratedScannerTool(_toolId))
            {
                return InteractionValidationResult.InvalidTargetState;
            }

            if (context.PlayerState == null)
            {
                return InteractionValidationResult.InvalidRequester;
            }

            // Cannot pick up tool if carrying an Energy Core
            if (context.PlayerState.Object != null && context.PlayerState.Object.IsValid)
            {
                if (context.PlayerState.CarriedCoreId.IsValid || EchoProtocol.Networking.AlienHuntMission.IsCarrying(context.PlayerState.gameObject))
                {
                    return InteractionValidationResult.InvalidTargetState;
                }

                // Cannot pick up tool if already holding a tool
                if (context.PlayerState.ToolId > 0)
                {
                    return InteractionValidationResult.InvalidTargetState;
                }
            }

            return InteractionValidationResult.Accepted;
        }

        protected override void ExecuteInteraction(in InteractionContext context)
        {
            if (IsPickedUp || !Object.HasStateAuthority)
            {
                return;
            }

            IsPickedUp = true;
            foreach (var c in GetComponentsInChildren<Collider>(true))
            {
                c.enabled = false;
            }
            OnReplicatedStateChanged();

            // Set authoritative tool ID on player
            if (context.PlayerState != null && context.PlayerState.Object != null && context.PlayerState.Object.IsValid)
            {
                if (RemainingUses > 0 &&
                    (_toolId == LobbyPlayerState.NoiseMakerToolId ||
                     _toolId == LobbyPlayerState.DoorJammerToolId))
                {
                    context.PlayerState.SetGameplayToolId(
                        _toolId,
                        RemainingUses);
                }
                else
                {
                    context.PlayerState.SetGameplayToolId(_toolId);
                }

                int? remainingCharges = null;
                if (_toolId == LobbyPlayerState.NoiseMakerToolId ||
                    _toolId == LobbyPlayerState.DoorJammerToolId)
                    remainingCharges = context.PlayerState.TeamToolUsesRemaining;
                MatchAuthorityRuntime.Instance?.RecordPhase8ToolPickup(
                    Object.Id,
                    context.Player,
                    Runner.Tick.Raw,
                    remainingCharges);
            }

            try
            {
                ToolPickedUp?.Invoke(this, context.Player);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[NetworkToolPickup] ToolPickedUp event exception: {ex.Message}");
            }

            RuntimeLog.Log(RuntimeLogCategory.Inventory, $"[NetworkToolPickup] Player {context.Player} picked up tool '{_toolItemDefinition?.DisplayName ?? _toolId.ToString()}'.");
        }

        private void TryRegisterPhase8SceneSpawn()
        {
            if (_phase8SceneSourceRegistered || Object == null || !Object.IsValid ||
                !Object.HasStateAuthority || !Object.NetworkTypeId.IsSceneObject ||
                IsPickedUp || Runner == null) return;

            var authority = MatchAuthorityRuntime.Instance;
            if (authority != null && authority.TryRecordPhase8SceneToolSpawn(
                    Object.Id, _toolId, Runner.Tick.Raw))
                _phase8SceneSourceRegistered = true;
        }

        public override void FixedUpdateNetwork()
        {
            TryRegisterPhase8SceneSpawn();
            if (IsPickedUp)
            {
                foreach (var c in GetComponentsInChildren<Collider>(true))
                {
                    if (c.enabled) c.enabled = false;
                }
            }

            // DO NOT call Runner.Despawn(Object) on scene objects or during active render interpolation.
            // OnReplicatedStateChanged already disables colliders, visual renderers, and child GameObjects across all clients.
            // Calling Runner.Despawn on scene-placed network objects causes native AccessViolation (0xC0000005) in UnityPlayer.dll.
        }

        // ==========================================
        // IINTERACTABLE (LOCAL / OFFLINE FALLBACK)
        // ==========================================

        public bool CanInteract(GameObject interactor)
        {
            if (IsPickedUp || EchoProtocol.Salvage.SalvageRunState.IsIntegratedScannerTool(_toolId)) return false;
            if (interactor == null || EchoProtocol.Networking.AlienHuntMission.IsCarrying(interactor)) return false;

            var carrier = interactor.GetComponentInParent<PlayerEnergyCoreCarrier>();
            if (carrier != null && carrier.IsCarrying) return false;

            var lobbyState = interactor.GetComponentInParent<LobbyPlayerState>();
            if (lobbyState != null && lobbyState.Object != null && lobbyState.Object.IsValid && lobbyState.Object.Id.IsValid && lobbyState.Runner != null && lobbyState.Runner.IsRunning)
            {
                if (lobbyState.CarriedCoreId.IsValid) return false;
                if (lobbyState.ToolId > 0) return false;
            }

            var inventory = interactor.GetComponentInParent<PlayerInventory>();
            if (inventory != null && inventory.TeamToolSlot != null) return false;

            return true;
        }

        public void Interact(GameObject interactor)
        {
            if (interactor == null) return;

            // In networked gameplay, forward to NetworkPlayerInteractor
            var interactorComp = interactor.GetComponentInParent<NetworkPlayerInteractor>();
            if (interactorComp != null && interactorComp.Object != null && interactorComp.Object.IsValid && Object != null && Object.IsValid)
            {
                interactorComp.RequestInteraction(this);
                return;
            }

            // Local fallback (offline testing / single player / scene object without network authority)
            GiveToPlayerLocal(interactor);
        }

        private void GiveToPlayerLocal(GameObject interactor)
        {
            var inv = interactor.GetComponentInParent<PlayerInventory>();
            if (inv != null)
            {
                EnsureToolItemDefinition();
                if (_toolItemDefinition != null)
                {
                    if (inv.TryAdd(_toolItemDefinition))
                    {
                        IsPickedUp = true;
                        OnReplicatedStateChanged();
                    }
                }
            }
        }

        private void EnsureToolItemDefinition()
        {
            if (_toolItemDefinition != null) return;

            _toolItemDefinition = Resources.Load<InventoryItemDefinition>("SO_FieldScanner_ItemDefinition");
#if UNITY_EDITOR
            if (_toolItemDefinition == null)
            {
                _toolItemDefinition = UnityEditor.AssetDatabase.LoadAssetAtPath<InventoryItemDefinition>(
                    "Assets/ScriptableObjects/Inventory/SO_FieldScanner_ItemDefinition.asset");
            }
#endif
        }

        private static GameObject FindLocalPlayer()
        {
            foreach (var interactor in FindObjectsByType<NetworkPlayerInteractor>(FindObjectsInactive.Exclude))
            {
                if (interactor.Object != null && interactor.Object.HasInputAuthority)
                {
                    return interactor.gameObject;
                }
            }

            return null;
        }
    }
}
