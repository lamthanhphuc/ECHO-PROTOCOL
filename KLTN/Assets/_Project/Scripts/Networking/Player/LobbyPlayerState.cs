using EchoProtocol.Pets;
using System;
using EchoProtocol.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using EchoProtocol.Networking.Authority;
using EchoProtocol.UI.MainMenu;
using UnityEngine;

namespace EchoProtocol.Networking
{
    public static class RpcRequesterResolver
    {
        public static bool TryResolveEffectiveRequester(
            PlayerRef rpcSource,
            PlayerRef inputAuthority,
            bool hasStateAuthority,
            bool hasInputAuthority,
            out PlayerRef effectiveRequester)
        {
            if (rpcSource.IsRealPlayer)
            {
                effectiveRequester = rpcSource;
                return true;
            }

            // Fusion Host Mode may execute a locally-owned InputAuthority -> StateAuthority
            // RPC with RpcInfo.Source == PlayerRef.None.
            // Only that exact "None" case is eligible for the Host-local fallback.
            if (rpcSource.IsNone &&
                hasStateAuthority &&
                hasInputAuthority &&
                inputAuthority.IsRealPlayer)
            {
                effectiveRequester = inputAuthority;
                return true;
            }

            effectiveRequester = PlayerRef.None;
            return false;
        }
    }

    public enum LobbySelectionKind { Team = 1, Tool = 2, Character = 3, Pet = 4, PetSkin = 5, CharacterOutfit = 6 }

    public enum LobbySelectionError
    {
        None,
        InvalidPlayer,
        InvalidSelection,
        ToolAlreadyClaimed,
        SelectionLockedWhileReady,
        NotInputAuthority,
        OwnershipNotVerified,
        ToolEntitlementExpired,
    }

    public static class LobbySelectionEntitlements
    {
        public static bool TryGetRequiredItems(LobbySelectionKind kind, int characterId,
            int requestedId, out string[] requiredItemIds)
        {
            requiredItemIds = Array.Empty<string>();
            switch (kind)
            {
                case LobbySelectionKind.Character:
                    if (!CharacterShopAssets.TryGetByCharacterId(requestedId, out var character))
                        return false;
                    if (!character.DefaultOwned)
                        requiredItemIds = new[] { character.ItemId };
                    return true;
                case LobbySelectionKind.CharacterOutfit:
                    if (!CharacterShopAssets.TryGetByCharacterId(characterId, out var parent)
                        || !CharacterOutfitShopAssets.TryGet(characterId, requestedId, out var outfit))
                        return false;
                    if (!parent.DefaultOwned && !outfit.DefaultOwned)
                        requiredItemIds = new[] { parent.ItemId, outfit.ItemId };
                    else if (!parent.DefaultOwned)
                        requiredItemIds = new[] { parent.ItemId };
                    else if (!outfit.DefaultOwned)
                        requiredItemIds = new[] { outfit.ItemId };
                    return true;
                case LobbySelectionKind.Tool:
                    if (requestedId == 0) return true;
                    if (!TeamToolShopAssets.TryGetByToolId(requestedId, out var tool))
                        return false;
                    requiredItemIds = new[] { tool.ItemId };
                    return true;
                case LobbySelectionKind.Pet:
                    if (requestedId == 0) return true;
                    if (!PetShopAssets.TryGetPet(requestedId, out var pet)) return false;
                    requiredItemIds = new[] { pet.ItemId };
                    return true;
                case LobbySelectionKind.PetSkin:
                    if (!PetShopAssets.TryGetPet(characterId, out var petParent)
                        || !PetShopAssets.TryGetSkin(characterId, requestedId, out var skin))
                        return false;
                    if (!skin.DefaultOwned)
                        requiredItemIds = new[] { petParent.ItemId, skin.ItemId };
                    else
                        requiredItemIds = new[] { petParent.ItemId };
                    return true;
                default:
                    return false;
            }
        }
    }

    public static class LobbyPetSelectionRequestGuard
    {
        public static bool IsCurrent(
            int requestSerial,
            int currentRequestSerial,
            int relatedSerial,
            int currentRelatedSerial,
            int? requiredParentPetId,
            int currentPetId,
            string requestUserId,
            string currentUserId,
            string requestMatchId,
            string currentMatchId,
            bool matchStartPending)
        {
            return requestSerial == currentRequestSerial
                && relatedSerial == currentRelatedSerial
                && (!requiredParentPetId.HasValue || requiredParentPetId.Value == currentPetId)
                && string.Equals(requestUserId, currentUserId, StringComparison.Ordinal)
                && string.Equals(requestMatchId, currentMatchId, StringComparison.Ordinal)
                && !matchStartPending;
        }
    }

    public readonly struct LobbySelectionResult
    {
        public LobbySelectionResult(LobbySelectionKind kind, int requestedId, bool accepted, LobbySelectionError error)
        {
            Kind = kind;
            RequestedId = requestedId;
            Accepted = accepted;
            Error = error;
        }

        public LobbySelectionKind Kind { get; }
        public int RequestedId { get; }
        public bool Accepted { get; }
        public LobbySelectionError Error { get; }
    }

    [Serializable]
    public sealed class LobbyToolDefinition
    {
        [SerializeField, Min(1)] private int _id;
        [SerializeField] private string _displayName = string.Empty;
        [SerializeField] private bool _isUnique = true;

        public int Id => _id;
        public string DisplayName => _displayName;
        public bool IsUnique => _isUnique;
    }

    /// <summary>
    /// Authoritative per-player lobby selection. The same owned object can later carry team/tool choices.
    /// </summary>
    public sealed class LobbyPlayerState : NetworkBehaviour
    {
        public static event Action AnyStateChanged;
        public static event Action<LobbySelectionResult> LocalSelectionRequestCompleted;

        [SerializeField, Min(1)] private int _teamCount = 4;
        [SerializeField] private LobbyToolDefinition[] _toolDefinitions = Array.Empty<LobbyToolDefinition>();
        private int _characterSelectionSerial;
        private int _outfitSelectionSerial;
        private int _toolSelectionSerial;
        private int _petSelectionSerial;
        private int _petSkinSelectionSerial;

        [Networked, OnChangedRender(nameof(HandleSelectionChanged))]
        public NetworkBool IsReady { get; private set; }

        [Networked, OnChangedRender(nameof(HandleSelectionChanged))]
        public NetworkString<_32> OperatorName { get; private set; }

        [Networked, OnChangedRender(nameof(HandleSelectionChanged))]
        public int TeamId { get; private set; }

        [Networked, OnChangedRender(nameof(HandleSelectionChanged))]
        public int CharacterId { get; private set; }
        [Networked, OnChangedRender(nameof(HandleSelectionChanged))]
        public int CharacterOutfitId { get; private set; }

        [Networked, OnChangedRender(nameof(HandleSelectionChanged))]
        public int ToolId { get; private set; }

        [Networked]
        public NetworkBool IsGameplayPlayer { get; private set; }

        [Networked]
        public NetworkBool GameplaySpawnReady { get; private set; }

        [Networked]
        public NetworkBool Disconnected { get; private set; }

        [Networked]
        internal NetworkBool RematchRequested { get; set; }

        [Networked] public NetworkBool HasObjectiveContribution { get; set; }
        [Networked] public int ObjectiveActions { get; set; }
        [Networked] public long DisconnectExpiresAtUtc { get; private set; }
        [Networked] private int HandoffSnapshotRevision { get; set; }

        internal void MarkHandoffSnapshotAuthoritative()
        {
            if (Object != null && Object.IsValid && Object.HasStateAuthority)
                HandoffSnapshotRevision++;
        }

        public void SetDisconnectedAuthoritative(bool disconnected)
        {
            if (Object != null && Object.IsValid && Object.HasStateAuthority)
            {
                Disconnected = disconnected;
                if (!disconnected) DisconnectExpiresAtUtc = 0;
                else if (DisconnectExpiresAtUtc == 0)
                    DisconnectExpiresAtUtc = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
                        + (long)(Runner.GetComponent<FusionPlayerLifecycle>()?.ReconnectGraceSeconds ?? 300f);
            }
        }

        public void ResetForLobbyAuthoritative()
        {
            if (Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority)
            {
                return;
            }

            IsReady = false;
            IsGameplayPlayer = false;
            HasObjectiveContribution = false;
            ObjectiveActions = 0;
            DisconnectExpiresAtUtc = 0;
            GameplaySpawnReady = false;
            IsCoreStabilized = false;
            CarriedCoreId = default;
            Disconnected = false;
            TeamToolUsesRemaining = 0;

            AnyStateChanged?.Invoke();
        }

        public const int FieldScannerToolId = 1;
        public const int NoiseMakerToolId = 2;
        public const int FirstAidKitToolId = 3;
        public const int DoorJammerToolId = 4;
        public const int CoreStabilizerToolId = 6;
        public const int MultiUseTeamToolUses = 3;
        public static int ConfiguredMultiUseTeamToolUses => (int)EchoProtocol.Networking.Authority.RemoteFixedBalanceSnapshot.GameplayValue(
            "multiUseToolCharges", MultiUseTeamToolUses);

        [Networked]
        public NetworkString<_64> BackendUserId { get; private set; }

        [Networked]
        public NetworkString<_64> BackendMatchId { get; private set; }

        // Snapshot-safe reconnect identity. The raw Fusion connection
        // token remains local and is never replicated.
        [Networked]
        public NetworkString<_64> ReconnectTokenHash { get; private set; }

        public void SetReconnectTokenHashAuthoritative(
            string tokenHash)
        {
            if (Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority
                || string.IsNullOrWhiteSpace(tokenHash)
                || tokenHash.Length != 64)
            {
                return;
            }

            ReconnectTokenHash =
                tokenHash;
        }

        [Networked, OnChangedRender(nameof(HandleFusionActorNumberChanged))]
        public int FusionActorNumber { get; private set; }

        [Networked]
        public int RuntimePlayerIdValue { get; private set; }

        [Networked, OnChangedRender(nameof(HandleSelectionChanged))]
        public NetworkId CarriedCoreId { get; private set; }

        [Networked]
        public NetworkBool IsCoreStabilized { get; private set; }

        [Networked, OnChangedRender(nameof(HandleSelectionChanged))]
        public int TeamToolUsesRemaining { get; private set; }

        public bool IsStabilizerBuffed =>
            IsCoreStabilized;

        public bool HasVerifiedBackendIdentity => BackendUserId.Length > 0;

        private void HandleFusionActorNumberChanged()
        {
            AnyStateChanged?.Invoke();

            if (Object == null
                || !Object.IsValid
                || !Object.HasInputAuthority
                || FusionActorNumber < 1)
            {
                return;
            }

            MatchAuthorityRuntime
                .EnsureExists(NetworkBootstrap.Instance)
                .TrySubmitLocalIdentity(
                    this,
                    NetworkBootstrap.Instance?.ReconnectIdentityPending == true);
        }


        public int TeamCount => _teamCount;
        public IReadOnlyList<LobbyToolDefinition> ToolDefinitions => _toolDefinitions;

        public bool TrySetRuntimePlayerIdAuthoritative(
            int playerIdValue)
        {
            if (Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority
                || playerIdValue <= 0)
            {
                return false;
            }

            if (RuntimePlayerIdValue > 0
                && RuntimePlayerIdValue != playerIdValue)
            {
                return false;
            }

            RuntimePlayerIdValue = playerIdValue;
            return true;
        }

        public void InitializeAuthoritativeSelection(int teamId, int toolId, bool isGameplayPlayer)
        {
            TeamId = teamId;
            ToolId = toolId;
            TeamToolUsesRemaining = UsesForTool(toolId);
            IsReady = false;
            IsGameplayPlayer = isGameplayPlayer;
            GameplaySpawnReady = false;
            IsCoreStabilized = false;
            if (!isGameplayPlayer) CarriedCoreId = default;
        }

        public void MarkGameplaySpawnReadyAuthoritative()
        {
            if (Object != null && Object.IsValid && Object.HasStateAuthority && IsGameplayPlayer)
                GameplaySpawnReady = true;
        }

        public void SetStabilizerBuffedAuthoritative(
            bool buffed)
        {
            if (Object != null
                && Object.IsValid
                && Object.HasStateAuthority)
            {
                IsCoreStabilized = buffed;
            }
        }

        public void SetCoreStabilizedAuthoritative(
            bool stabilized)
        {
            SetStabilizerBuffedAuthoritative(
                stabilized);
        }

        public bool TryBeginCarryingCore(NetworkId coreId)
        {
            if (!Object.HasStateAuthority || !IsGameplayPlayer || !coreId.IsValid
                || CarriedCoreId.IsValid)
            {
                return false;
            }

            CarriedCoreId = coreId;
            return true;
        }

        public bool TryClearCarriedCore(
            NetworkId expectedCoreId)
        {
            if (!Object.HasStateAuthority
                || !CarriedCoreId.IsValid
                || CarriedCoreId != expectedCoreId)
            {
                return false;
            }

            CarriedCoreId = default;
            return true;
        }

        public void SetGameplayToolId(int toolId)
        {
            SetGameplayToolId(
                toolId,
                UsesForTool(toolId));
        }

        public void SetGameplayToolId(
            int toolId,
            int remainingUses)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority
                || toolId < 0 || toolId > 6)
            {
                return;
            }

            ToolId = toolId;
            TeamToolUsesRemaining =
                toolId == FirstAidKitToolId && EchoProtocol.Salvage.SalvageSite.IsActive ? Mathf.Clamp(remainingUses,1,2) : toolId == 0
                    ? 0
                    : toolId == NoiseMakerToolId
                      || toolId == DoorJammerToolId
                        ? Mathf.Clamp(
                            remainingUses,
                            1,
                            MultiUseTeamToolUses)
                        : 0;
            AnyStateChanged?.Invoke();
        }

        public bool ConsumeTeamToolUseAuthoritative()
        {
            if (Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority
                || ToolId <= 0)
            {
                return false;
            }

            if ((ToolId == NoiseMakerToolId
                 || ToolId == DoorJammerToolId)
                && TeamToolUsesRemaining > 1)
            {
                TeamToolUsesRemaining--;
                AnyStateChanged?.Invoke();
                return true;
            }

            ToolId = 0;
            TeamToolUsesRemaining = 0;
            AnyStateChanged?.Invoke();
            return true;
        }

        private static int UsesForTool(int toolId) =>
            toolId == NoiseMakerToolId
                || toolId == DoorJammerToolId
                ? ConfiguredMultiUseTeamToolUses
                : 0;

        [Networked] public Vector2 LobbyLookAngles { get; private set; }
        public void RequestLobbyLook(Vector2 angles)
        {
            if(Object==null || !Object.IsValid || !Object.HasInputAuthority || IsGameplayPlayer)return;
            if(Object.HasStateAuthority) ApplyLobbyLook(angles);
            else RpcLobbyLook(angles);
        }
        private void ApplyLobbyLook(Vector2 angles)
        {
            if(IsGameplayPlayer || float.IsNaN(angles.x) || float.IsNaN(angles.y)
                || float.IsInfinity(angles.x) || float.IsInfinity(angles.y))return;
            LobbyLookAngles=new Vector2(Mathf.Clamp(angles.x,-28f,28f),Mathf.Clamp(angles.y,-16f,16f));
        }
        [Rpc(RpcSources.InputAuthority,RpcTargets.StateAuthority)]
        private void RpcLobbyLook(Vector2 angles,RpcInfo info=default)
        {
            if(!TryResolveOwnedRequester(info.Source,out _))return;
            ApplyLobbyLook(angles);
        }

        private const float IdentityRetryIntervalSeconds = 1f;
        private float _nextIdentityRetryAt;

        private bool _pendingReadyRequest;
        private NetworkBool _pendingReadyValue;

        internal bool HasSpawnedState { get; private set; }

        public override void Spawned()
        {
            HasSpawnedState = true;
            _pet = GetComponent<PetCompanionController>();
            if (_pet == null) _pet = gameObject.AddComponent<PetCompanionController>();
            AnyStateChanged?.Invoke();
            if (Object.HasInputAuthority)
            {
                if (!IsGameplayPlayer && GetComponent<EchoProtocol.UI.LobbySelectionMemory>() == null)
                    gameObject.AddComponent<EchoProtocol.UI.LobbySelectionMemory>();
                MatchAuthorityRuntime.EnsureExists(NetworkBootstrap.Instance)
                    .TrySubmitLocalIdentity(this, NetworkBootstrap.Instance?.ReconnectIdentityPending == true);
            }
        }

        private void Update()
        {
            if (Object == null
                || !Object.IsValid
                || !Object.HasInputAuthority
                || Runner == null
                || !Runner.IsRunning)
            {
                return;
            }

            // Migration assigns input authority after Spawned has run.
            if (!IsGameplayPlayer && GetComponent<EchoProtocol.UI.LobbySelectionMemory>() == null)
                gameObject.AddComponent<EchoProtocol.UI.LobbySelectionMemory>();

            var authority =
                MatchAuthorityRuntime
                    .EnsureExists(NetworkBootstrap.Instance);

            authority.RefreshJoinedSessionBindingIfChanged(
                Runner,
                this);

            if (_pendingReadyRequest
                && HasVerifiedBackendIdentity)
            {
                var pendingReadyValue =
                    _pendingReadyValue;

                _pendingReadyRequest =
                    false;

                RuntimeLog.Log(
                    RuntimeLogCategory.Lobby,
                    $"LPS|READY_FLUSH|player={Object.InputAuthority}|value={pendingReadyValue}");

                RpcRequestReady(
                    pendingReadyValue);
            }

            // Spawn, actor discovery and backend session attachment can
            // complete in different frames. Keep retrying the local identity
            // at a bounded rate until BackendUserId has been verified.
            if ((!HasVerifiedBackendIdentity
                    || BackendMatchId.ToString() != authority.MatchId.ToString("D")
                    || (Runner.IsServer && !authority.IsPlayerBound(
                        FusionActorNumber, BackendUserId.ToString())))
                && (Runner.IsServer || FusionActorNumber > 0)
                && Time.unscaledTime >= _nextIdentityRetryAt)
            {
                _nextIdentityRetryAt =
                    Time.unscaledTime
                    + IdentityRetryIntervalSeconds;

                authority.TrySubmitLocalIdentity(
                    this,
                    true);
            }
        }

        public override void Despawned(NetworkRunner runner, bool hasState)
        {
            HasSpawnedState = false;
            _pendingReadyRequest = false;

            if (_pet != null) Destroy(_pet);
            AnyStateChanged?.Invoke();
        }

        public bool RequestReady(bool isReady)
        {
            if (isReady && EchoProtocol.UI.LobbySelectionMemory.IsRestoring(this)) return false;
            if (Object == null
                || !Object.IsValid
                || !Object.HasInputAuthority)
            {
                Debug.LogWarning(
                    "[LobbyPlayerState] Rejected local ready request: object has no input authority.");

                return false;
            }

            if (!HasVerifiedBackendIdentity)
            {
                _pendingReadyRequest =
                    true;

                _pendingReadyValue =
                    isReady;

                MatchAuthorityRuntime
                    .EnsureExists(
                        NetworkBootstrap.Instance)
                    .TrySubmitLocalIdentity(
                        this,
                        force: true);

                RuntimeLog.Log(
                    RuntimeLogCategory.Lobby,
                    $"LPS|READY_QUEUED|player={Object.InputAuthority}|value={isReady}");

                return true;
            }

            _pendingReadyRequest =
                false;

            RpcRequestReady(
                isReady);

            return true;
        }
        public bool RequestOperatorName(string name)
        {
            if (Object == null || !Object.IsValid || !Object.HasInputAuthority) return false;
            var normalized = NormalizeOperatorName(name);
            if (normalized.Length == 0) return false;
            RpcRequestOperatorName(normalized);
            return true;
        }

        public static string NormalizeOperatorName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return string.Empty;
            var result = new System.Text.StringBuilder(32);
            foreach (var character in name.Trim())
            {
                if (char.IsControl(character) || char.IsSurrogate(character)) continue;
                result.Append(character);
                if (result.Length == 32) break;
            }
            return result.ToString().Trim();
        }

[Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestOperatorName(string name, RpcInfo info = default)
        {
            if (!TryResolveOwnedRequester(info.Source, out _)) return;

            var normalized =
                NormalizeOperatorName(name);

            if (normalized.Length == 0) return;

            OperatorName =
                normalized;

            AnyStateChanged?.Invoke();
        }

        public void SubmitJoinProof(
            string proof,
            int actorNumber)
        {
            if (!Object.HasInputAuthority
                || string.IsNullOrWhiteSpace(proof))
            {
                return;
            }

            RpcSubmitJoinProof(
                proof,
                actorNumber);
        }

        public void ApplyVerifiedBackendIdentity(
            string userId, Guid matchId)
        {
            if (!Object.HasStateAuthority
                || !Guid.TryParse(userId, out _))
            {
                return;
            }

            BackendUserId =
                userId;
            BackendMatchId = matchId.ToString("D");

            NetworkBootstrap.Instance
                ?.RequestHostMigrationSnapshotCheckpoint(
                    "backend-identity-verified");

            if (Object.InputAuthority.IsRealPlayer)
            {
                RpcConfirmBackendIdentity(
                    Object.InputAuthority);
            }

            AnyStateChanged?.Invoke();
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
        private void RpcConfirmBackendIdentity(
            [RpcTarget] PlayerRef target)
        {
            NetworkBootstrap.Instance
                ?.MarkReconnectProofSubmitted();
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcSubmitJoinProof(
            string proof,
            int actorNumber,
            RpcInfo info = default)
        {
            if (!TryResolveOwnedRequester(
                    info.Source,
                    out var requester))
            {
                return;
            }

            var actualActor =
                Runner.GetPlayerActorId(requester)
                ?? requester.PlayerId;

            if (actualActor != actorNumber)
            {
                Debug.LogWarning(
                    $"[LobbyPlayerState] Join proof actor mismatch for {requester}.");

                return;
            }

            MatchAuthorityRuntime
                .EnsureExists(NetworkBootstrap.Instance)
                .BindPlayerFromProof(
                    this,
                    actorNumber,
                    proof);
        }

        public bool RequestTeam(int teamId)
        {
            if (!CanSendSelectionRequest(
                    LobbySelectionKind.Team,
                    teamId))
            {
                return false;
            }

            RpcRequestTeam(teamId);
            return true;
        }

        public bool RequestTool(int toolId)
        {
            if (!CanSendSelectionRequest(
                    LobbySelectionKind.Tool,
                    toolId))
            {
                return false;
            }

            RpcRequestTool(toolId);
            return true;
        }

        public bool RequestPet(int petId)
        {
            if (!CanSendSelectionRequest(
                    LobbySelectionKind.Pet,
                    petId))
            {
                return false;
            }

            RpcRequestPet(petId);
            return true;
        }

        [Rpc(
            RpcSources.InputAuthority,
            RpcTargets.StateAuthority,
            HostMode = RpcHostMode.SourceIsHostPlayer)]
        private void RpcRequestPet(
            int petId,
            RpcInfo info = default)
        {
            if (!TryResolveRequester(
                    info.Source,
                    out var requester))
            {
                return;
            }

            int serial = ++_petSelectionSerial;
            var error =
                ValidateOwnedRequest(requester);

            if (error == LobbySelectionError.None
                && (IsReady || IsGameplayPlayer))
            {
                error =
                    LobbySelectionError.SelectionLockedWhileReady;
            }

            if (error == LobbySelectionError.None
                && (petId < 0 || petId > 4))
            {
                error =
                    LobbySelectionError.InvalidSelection;
            }

            string[] requiredItems = Array.Empty<string>();
            if (error == LobbySelectionError.None
                && !LobbySelectionEntitlements.TryGetRequiredItems(
                    LobbySelectionKind.Pet, 0, petId, out requiredItems))
                error = LobbySelectionError.InvalidSelection;
            if (error == LobbySelectionError.None && requiredItems.Length > 0)
            {
                ConfirmOwnedSelection(requester, LobbySelectionKind.Pet,
                    petId, petId, requiredItems, serial, _petSkinSelectionSerial);
                return;
            }

            if (error == LobbySelectionError.None)
            {
                if (PetId != petId)
                {
                    PetSkinId = 0;
                }

                PetId =
                    petId;

                if (PetId == 0)
                {
                    PetSkinId = 0;
                }

                AnyStateChanged?.Invoke();
            }

            SendSelectionResult(
                requester,
                LobbySelectionKind.Pet,
                petId,
                error);
        }

        public bool RequestPetSkin(int skinId)
        {
            if (!CanSendSelectionRequest(
                    LobbySelectionKind.PetSkin,
                    skinId))
            {
                return false;
            }

            RpcRequestPetSkin(skinId);
            return true;
        }

        [Rpc(
            RpcSources.InputAuthority,
            RpcTargets.StateAuthority,
            HostMode = RpcHostMode.SourceIsHostPlayer)]
        private void RpcRequestPetSkin(
            int skinId,
            RpcInfo info = default)
        {
            if (!TryResolveRequester(
                    info.Source,
                    out var requester))
            {
                return;
            }

            int serial = ++_petSkinSelectionSerial;
            var error =
                ValidateOwnedRequest(requester);

            if (error == LobbySelectionError.None
                && (IsReady || IsGameplayPlayer))
            {
                error =
                    LobbySelectionError.SelectionLockedWhileReady;
            }

            if (error == LobbySelectionError.None
                && PetId <= 0)
            {
                error =
                    LobbySelectionError.InvalidSelection;
            }

            if (error == LobbySelectionError.None
                && (skinId < 0
                    || skinId >= PetSkinLibrary.SkinCount))
            {
                error =
                    LobbySelectionError.InvalidSelection;
            }

            string[] requiredItems = Array.Empty<string>();
            if (error == LobbySelectionError.None
                && !LobbySelectionEntitlements.TryGetRequiredItems(
                    LobbySelectionKind.PetSkin, PetId, skinId, out requiredItems))
                error = LobbySelectionError.InvalidSelection;
            if (error == LobbySelectionError.None && requiredItems.Length > 0)
            {
                ConfirmOwnedSelection(requester, LobbySelectionKind.PetSkin,
                    skinId, PetId, requiredItems, serial, _petSelectionSerial);
                return;
            }

            if (error == LobbySelectionError.None)
            {
                PetSkinId =
                    skinId;

                AnyStateChanged?.Invoke();
            }

            SendSelectionResult(
                requester,
                LobbySelectionKind.PetSkin,
                skinId,
                error);
        }

        [Networked, OnChangedRender(nameof(HandleSelectionChanged))] public int PetId { get; private set; }
        [Networked, OnChangedRender(nameof(HandleSelectionChanged))] public int PetSkinId { get; private set; }
        [Networked] public Vector3 PetPosition { get; private set; }
        [Networked] public Quaternion PetRotation { get; private set; }
        [Networked] public PetMotion PetMotion { get; private set; }
        [Networked] public float PetAnimationStartTime { get; private set; }
        public bool GetPetRenderPose(out Vector3 position, out Quaternion rotation, out PetMotion motion, out float startTime, out float renderTime)
        {
            position=PetPosition; rotation=PetRotation; motion=PetMotion; startTime=PetAnimationStartTime;
            // Snapshot endpoints can remain unchanged for stationary lobby pets.
            // Fusion's render clock keeps advancing between network updates.
            renderTime=Object.HasStateAuthority ? Runner.LocalRenderTime : Runner.RemoteRenderTime;
            if (!TryGetSnapshotsBuffers(out var from, out var to, out var alpha)) return false;
            var ids=GetPropertyReader<int>(nameof(PetId));
            if(ids.Read(from)!=PetId || ids.Read(to)!=PetId) return false;
            var positions=GetPropertyReader<Vector3>(nameof(PetPosition));
            var rotations=GetPropertyReader<Quaternion>(nameof(PetRotation));
            var motions=GetPropertyReader<PetMotion>(nameof(PetMotion));
            var starts=GetPropertyReader<float>(nameof(PetAnimationStartTime));
            var first=positions.Read(from); var last=positions.Read(to);
            bool teleport=Vector3.Distance(first,last)>5f;
            position=teleport ? last : Vector3.Lerp(first,last,alpha);
            rotation=Quaternion.Slerp(rotations.Read(from),rotations.Read(to),alpha);
            motion=motions.Read(teleport ? to : from); startTime=starts.Read(teleport ? to : from);
            return true;
        }
        private PetCompanionController _pet;
        public void SetPetPose(Vector3 position, Quaternion rotation, PetMotion motion)
        {
            if (Object == null || !Object.HasStateAuthority) return;
            if (PetMotion != motion) PetAnimationStartTime = (float)Runner.SimulationTime;
            PetPosition = position; PetRotation = rotation; PetMotion = motion;
        }
        [Networked] public NetworkBool IsLobbyHost { get; private set; }

        public override void FixedUpdateNetwork()
        {
            if (Object.HasStateAuthority)
                IsLobbyHost = Runner.IsServer && Object.InputAuthority == Runner.LocalPlayer;
            // PlayerRef may remain stable after reconnect while the
            // Photon transport ActorNumber changes. State Authority
            // resolves the real current actor and replicates it.
            if (Object != null
                && Object.IsValid
                && Object.HasStateAuthority
                && Runner != null
                && Runner.IsRunning
                && Object.InputAuthority.IsRealPlayer)
            {
                var authoritativeActor =
                    Runner.GetPlayerActorId(
                        Object.InputAuthority);

                var resolvedActor = 0;

                if (authoritativeActor.HasValue
                    && authoritativeActor.Value > 0)
                {
                    resolvedActor =
                        authoritativeActor.Value;
                }
                else if (Runner.IsServer
                    && Object.InputAuthority
                        == Runner.LocalPlayer
                    && Object.InputAuthority.IsRealPlayer
                    && Object.InputAuthority.PlayerId > 0)
                {
                    // Host-local fallback only.
                    resolvedActor =
                        Object.InputAuthority.PlayerId;
                }

                if (resolvedActor > 0
                    && FusionActorNumber
                        != resolvedActor)
                {
                    FusionActorNumber =
                        resolvedActor;

                    if (Object.HasInputAuthority)
                    {
                        MatchAuthorityRuntime
                            .EnsureExists(
                                NetworkBootstrap.Instance)
                            .TrySubmitLocalIdentity(
                                this,
                                NetworkBootstrap.Instance
                                    ?.ReconnectIdentityPending
                                    == true);
                    }
                }
            }

            if (Object.HasStateAuthority && _pet != null) _pet.TickAuthority(Runner.DeltaTime);
        }

        public bool RequestCharacter(int characterId)
        {
            if (!CanSendSelectionRequest(LobbySelectionKind.Character, characterId)) return false;
            RpcRequestCharacter(characterId);
            return true;
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestCharacter(int characterId, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester))
                return;

            int serial = ++_characterSelectionSerial;
            var error =
                ValidateOwnedRequest(requester);

            if (error == LobbySelectionError.None
                && (IsReady || IsGameplayPlayer))
            {
                error =
                    LobbySelectionError.SelectionLockedWhileReady;
            }

            if (error == LobbySelectionError.None
                && !CharacterShopAssets.TryGetByCharacterId(characterId, out _))
            {
                error =
                    LobbySelectionError.InvalidSelection;
            }

            string[] requiredItems = Array.Empty<string>();
            if (error == LobbySelectionError.None
                && !LobbySelectionEntitlements.TryGetRequiredItems(
                    LobbySelectionKind.Character, 0, characterId, out requiredItems))
                error = LobbySelectionError.InvalidSelection;
            if (error == LobbySelectionError.None && requiredItems.Length > 0)
            {
                ConfirmOwnedSelection(requester, LobbySelectionKind.Character,
                    characterId, 0, requiredItems, serial);
                return;
            }

            if (error == LobbySelectionError.None)
            {
                if (CharacterId != characterId)
                    CharacterOutfitId = 0;

                CharacterId =
                    characterId;

                AnyStateChanged?.Invoke();
            }

            SendSelectionResult(
                requester,
                LobbySelectionKind.Character,
                characterId,
                error);
        }


        public bool RequestCharacterOutfit(int outfitId)
        {
            if (!CanSendSelectionRequest(
                    LobbySelectionKind.CharacterOutfit,
                    outfitId))
            {
                return false;
            }

            RpcRequestCharacterOutfit(outfitId);
            return true;
        }

        [Rpc(
            RpcSources.InputAuthority,
            RpcTargets.StateAuthority,
            HostMode = RpcHostMode.SourceIsHostPlayer)]
        private void RpcRequestCharacterOutfit(
            int outfitId,
            RpcInfo info = default)
        {
            if (!TryResolveRequester(
                    info.Source,
                    out var requester))
            {
                return;
            }

            int serial = ++_outfitSelectionSerial;
            var error =
                ValidateOwnedRequest(requester);

            if (error == LobbySelectionError.None
                && (IsReady || IsGameplayPlayer))
            {
                error =
                    LobbySelectionError.SelectionLockedWhileReady;
            }

            if (error == LobbySelectionError.None
                && !CharacterShopAssets.TryGetByCharacterId(CharacterId, out _))
            {
                error =
                    LobbySelectionError.InvalidSelection;
            }

            if (error == LobbySelectionError.None
                && CharacterShopAssets.TryGetByCharacterId(CharacterId, out var definition)
                && (outfitId < 0 || outfitId >= definition.OutfitCount))
            {
                error =
                    LobbySelectionError.InvalidSelection;
            }

            string[] requiredItems = Array.Empty<string>();
            if (error == LobbySelectionError.None
                && !LobbySelectionEntitlements.TryGetRequiredItems(
                    LobbySelectionKind.CharacterOutfit, CharacterId, outfitId, out requiredItems))
                error = LobbySelectionError.InvalidSelection;
            if (error == LobbySelectionError.None && requiredItems.Length > 0)
            {
                ConfirmOwnedSelection(requester, LobbySelectionKind.CharacterOutfit,
                    outfitId, CharacterId, requiredItems, serial);
                return;
            }

            if (error == LobbySelectionError.None)
            {
                CharacterOutfitId =
                    outfitId;

                AnyStateChanged?.Invoke();
            }

            SendSelectionResult(
                requester,
                LobbySelectionKind.CharacterOutfit,
                outfitId,
                error);
        }
        private bool CanSendSelectionRequest(LobbySelectionKind kind, int requestedId)
        {
            if (!HasVerifiedBackendIdentity || NetworkBootstrap.IsHostMigrationReconciliationPending
                || NetworkBootstrap.Instance?.ReconnectIdentityPending == true)
            {
                LocalSelectionRequestCompleted?.Invoke(new LobbySelectionResult(kind, requestedId,
                    false, LobbySelectionError.OwnershipNotVerified));
                return false;
            }
            if (NetworkBootstrap.Instance?.IsMatchStartPending == true)
            {
                Debug.LogWarning(
                    $"[LobbyPlayerState] Cannot request {kind}={requestedId}: match start is pending.");
                LocalSelectionRequestCompleted?.Invoke(
                    new LobbySelectionResult(
                        kind,
                        requestedId,
                        false,
                        LobbySelectionError.SelectionLockedWhileReady));
                return false;
            }

            if (Object.HasInputAuthority) return true;
            Debug.LogWarning($"[LobbyPlayerState] Cannot request {kind}={requestedId}: no input authority.");
            LocalSelectionRequestCompleted?.Invoke(
                new LobbySelectionResult(kind, requestedId, false, LobbySelectionError.NotInputAuthority));
            return false;
        }

        private int _readyRequestSerial;
        private float _nextLobbyToolCheck;

        public void RequestLobbyToolVerification()
        {
            if (Object != null && Object.IsValid && Object.HasInputAuthority && !IsGameplayPlayer)
                RpcVerifyLobbyTool();
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private async void RpcVerifyLobbyTool(RpcInfo info = default)
        {
            if (!TryResolveOwnedRequester(info.Source, out var requester) || IsGameplayPlayer
                || ValidateOwnedRequest(requester) != LobbySelectionError.None || Time.unscaledTime < _nextLobbyToolCheck)
                return;

            _nextLobbyToolCheck = Time.unscaledTime + 5f;
            await RevalidateLobbyToolAsync(requester);
        }

        internal async Task<bool> RevalidateLobbyToolAsync(PlayerRef requester)
        {
            int toolId = ToolId;
            int selection = _toolSelectionSerial;
            if (toolId == 0 || !LobbySelectionEntitlements.TryGetRequiredItems(LobbySelectionKind.Tool, 0, toolId, out var items))
                return true;

            var authority = MatchAuthorityRuntime.EnsureExists(NetworkBootstrap.Instance);
            var check = authority.CheckPlayerEntitlementsAsync(this, items);
            if (await Task.WhenAny(check, Task.Delay(3000)) != check
                || await check != PlayerEntitlementStatus.NotOwned)
                return true;

            if (Object == null || !Object.IsValid || IsGameplayPlayer || ToolId != toolId
                || selection != _toolSelectionSerial || ValidateOwnedRequest(requester) != LobbySelectionError.None)
                return true;

            _toolSelectionSerial++;
            IsReady = false;
            SetGameplayToolId(0);
            SendSelectionResult(requester, LobbySelectionKind.Tool, toolId, LobbySelectionError.ToolEntitlementExpired);
            return false;
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private async void RpcRequestReady(NetworkBool isReady, RpcInfo info = default)
        {
            if (!TryResolveOwnedRequester(info.Source, out var requester))
            {
                Debug.LogWarning(
                    $"[LobbyPlayerState] Rejected ready request from {info.Source}; owner is {Object.InputAuthority}.");
                return;
            }

            if (NetworkBootstrap.Instance?.IsMatchStartPending == true)
            {
                Debug.LogWarning(
                    $"[LobbyPlayerState] Ready change rejected while match start is pending for {requester}.");
                return;
            }

            if (!HasVerifiedBackendIdentity)
            {
                Debug.LogWarning(
                    $"[LobbyPlayerState] Ready rejected: player {requester} has no verified backend identity.");
                return;
            }

            if (!Runner.TryGetPlayerObject(requester, out var ownedObject) || ownedObject != Object)
            {
                Debug.LogWarning($"[LobbyPlayerState] Rejected ready request: {requester} does not own this player object.");
                return;
            }

            int request = ++_readyRequestSerial;
            int toolId = ToolId;
            int selection = _toolSelectionSerial;
            if (isReady && toolId != 0
                && (!await RevalidateLobbyToolAsync(requester) || Object == null || !Object.IsValid
                    || ValidateOwnedRequest(requester) != LobbySelectionError.None
                    || request != _readyRequestSerial || ToolId != toolId || selection != _toolSelectionSerial))
                return;

            IsReady = isReady;
            RuntimeLog.Log(
                RuntimeLogCategory.Lobby,
                $"[LobbyPlayerState] {requester} ready={isReady}.");
            AnyStateChanged?.Invoke();
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestTeam(int teamId, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester))
            {
                Debug.LogWarning(
                    $"[LobbyPlayerState] Rejected team request from {info.Source}; owner is {Object.InputAuthority}.");
                return;
            }

            var error = ValidateOwnedRequest(requester);
            if (error == LobbySelectionError.None && IsReady)
            {
                error = LobbySelectionError.SelectionLockedWhileReady;
            }
            if (error == LobbySelectionError.None && (teamId < 0 || teamId > _teamCount))
            {
                error = LobbySelectionError.InvalidSelection;
            }

            if (error == LobbySelectionError.None)
            {
                TeamId = teamId;
                AnyStateChanged?.Invoke();
            }

            SendSelectionResult(requester, LobbySelectionKind.Team, teamId, error);
        }

        [Rpc(RpcSources.InputAuthority, RpcTargets.StateAuthority)]
        private void RpcRequestTool(int toolId, RpcInfo info = default)
        {
            if (!TryResolveRequester(info.Source, out var requester))
            {
                Debug.LogWarning(
                    $"[LobbyPlayerState] Rejected tool request from {info.Source}; owner is {Object.InputAuthority}.");
                return;
            }

            int serial = ++_toolSelectionSerial;
            var error = ValidateOwnedRequest(requester);
            if (error == LobbySelectionError.None && toolId < 0)
            {
                error = LobbySelectionError.InvalidSelection;
            }
            if (error == LobbySelectionError.None
                && toolId == FirstAidKitToolId)
            {
                error = LobbySelectionError.InvalidSelection;
            }
            if (error == LobbySelectionError.None && IsReady)
            {
                error = LobbySelectionError.SelectionLockedWhileReady;
            }

            LobbyToolDefinition definition = null;
            if (error == LobbySelectionError.None && toolId != 0 && !TryGetTool(toolId, out definition))
            {
                error = LobbySelectionError.InvalidSelection;
            }
            if (error == LobbySelectionError.None && definition != null && definition.IsUnique && IsToolClaimedByAnother(toolId))
            {
                error = LobbySelectionError.ToolAlreadyClaimed;
            }

            string[] requiredItems = Array.Empty<string>();
            if (error == LobbySelectionError.None
                && !LobbySelectionEntitlements.TryGetRequiredItems(
                    LobbySelectionKind.Tool, 0, toolId, out requiredItems))
                error = LobbySelectionError.InvalidSelection;
            if (error == LobbySelectionError.None && requiredItems.Length > 0)
            {
                ConfirmOwnedSelection(requester, LobbySelectionKind.Tool,
                    toolId, 0, requiredItems, serial);
                return;
            }

            if (error == LobbySelectionError.None)
            {
                ToolId = toolId;
                AnyStateChanged?.Invoke();
            }

            SendSelectionResult(requester, LobbySelectionKind.Tool, toolId, error);
        }

        private async void ConfirmOwnedSelection(PlayerRef requester, LobbySelectionKind kind,
            int requestedId, int characterId, string[] requiredItems, int serial, int relatedSerial = -1)
        {
            string backendUserId = BackendUserId.ToString();
            string backendMatchId = BackendMatchId.ToString();
            bool verified = await MatchAuthorityRuntime.EnsureExists(NetworkBootstrap.Instance)
                .VerifyPlayerEntitlementsAsync(this, requiredItems);
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority
                || (kind == LobbySelectionKind.Character && serial != _characterSelectionSerial)
                || (kind == LobbySelectionKind.CharacterOutfit && serial != _outfitSelectionSerial)
                || (kind == LobbySelectionKind.Tool && serial != _toolSelectionSerial)
                || (kind == LobbySelectionKind.Pet && serial != _petSelectionSerial)
                || (kind == LobbySelectionKind.PetSkin && serial != _petSkinSelectionSerial))
                return;

            if ((kind == LobbySelectionKind.Pet || kind == LobbySelectionKind.PetSkin)
                && !LobbyPetSelectionRequestGuard.IsCurrent(
                    serial,
                    kind == LobbySelectionKind.Pet ? _petSelectionSerial : _petSkinSelectionSerial,
                    relatedSerial,
                    kind == LobbySelectionKind.Pet ? _petSkinSelectionSerial : _petSelectionSerial,
                    kind == LobbySelectionKind.PetSkin ? characterId : (int?)null,
                    PetId,
                    backendUserId,
                    BackendUserId.ToString(),
                    backendMatchId,
                    BackendMatchId.ToString(),
                    NetworkBootstrap.Instance?.IsMatchStartPending == true))
                return;

            var error = ValidateOwnedRequest(requester);
            if (error == LobbySelectionError.None && !verified)
                error = LobbySelectionError.OwnershipNotVerified;
            if (error == LobbySelectionError.None && IsReady)
                error = LobbySelectionError.SelectionLockedWhileReady;
            if (error == LobbySelectionError.None
                && kind != LobbySelectionKind.Tool && IsGameplayPlayer)
                error = LobbySelectionError.SelectionLockedWhileReady;
            if (error == LobbySelectionError.None && kind == LobbySelectionKind.CharacterOutfit
                && CharacterId != characterId)
                error = LobbySelectionError.InvalidSelection;
            if (error == LobbySelectionError.None && kind == LobbySelectionKind.Tool
                && (!TryGetTool(requestedId, out var definition)
                    || definition.IsUnique && IsToolClaimedByAnother(requestedId)))
                error = LobbySelectionError.ToolAlreadyClaimed;
            if (error == LobbySelectionError.None && kind == LobbySelectionKind.PetSkin
                && PetId != characterId)
                error = LobbySelectionError.InvalidSelection;

            if (error == LobbySelectionError.None)
            {
                switch (kind)
                {
                    case LobbySelectionKind.Character:
                        if (CharacterId != requestedId) CharacterOutfitId = 0;
                        CharacterId = requestedId;
                        break;
                    case LobbySelectionKind.CharacterOutfit:
                        CharacterOutfitId = requestedId;
                        break;
                    case LobbySelectionKind.Tool:
                        ToolId = requestedId;
                        break;
                    case LobbySelectionKind.Pet:
                        if (PetId != requestedId) PetSkinId = 0;
                        PetId = requestedId;
                        if (PetId == 0) PetSkinId = 0;
                        break;
                    case LobbySelectionKind.PetSkin:
                        PetSkinId = requestedId;
                        break;
                }
                AnyStateChanged?.Invoke();
            }
            SendSelectionResult(requester, kind, requestedId, error);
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

        private bool TryResolveOwnedRequester(PlayerRef source, out PlayerRef requester)
        {
            if (!RpcRequesterResolver.TryResolveEffectiveRequester(
                    source,
                    Object.InputAuthority,
                    Object.HasStateAuthority,
                    Object.HasInputAuthority,
                    out requester))
            {
                return false;
            }

            return Object.HasStateAuthority && requester == Object.InputAuthority;
        }

        private LobbySelectionError ValidateOwnedRequest(PlayerRef source)
        {
            if (NetworkBootstrap.Instance?.IsMatchStartPending == true)
            {
                return LobbySelectionError.SelectionLockedWhileReady;
            }

            if (!Object.HasStateAuthority || source != Object.InputAuthority)
            {
                return LobbySelectionError.InvalidPlayer;
            }
            return Runner.TryGetPlayerObject(source, out var ownedObject) && ownedObject == Object
                ? LobbySelectionError.None
                : LobbySelectionError.InvalidPlayer;
        }

        private bool TryGetTool(int toolId, out LobbyToolDefinition definition)
        {
            foreach (var tool in _toolDefinitions)
            {
                if (tool != null && tool.Id == toolId)
                {
                    definition = tool;
                    return true;
                }
            }
            definition = null;
            return false;
        }

        private bool IsToolClaimedByAnother(int toolId)
        {
            foreach (var player in Runner.ActivePlayers)
            {
                if (!Runner.TryGetPlayerObject(player, out var playerObject) || playerObject == Object) continue;
                if (playerObject.TryGetComponent<LobbyPlayerState>(out var state) && state.ToolId == toolId) return true;
            }
            return false;
        }

        private void SendSelectionResult(
            PlayerRef target,
            LobbySelectionKind kind,
            int requestedId,
            LobbySelectionError error)
        {
            var accepted = error == LobbySelectionError.None;
            RuntimeLog.Log(
                RuntimeLogCategory.Lobby,
                $"[LobbyPlayerState] {target} {kind}={requestedId}, accepted={accepted}, error={error}.");
            RpcSelectionResult(target, (int)kind, requestedId, accepted, (int)error);
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.InputAuthority)]
        private void RpcSelectionResult(
            [RpcTarget] PlayerRef target,
            int kind,
            int requestedId,
            NetworkBool accepted,
            int error)
        {
            LocalSelectionRequestCompleted?.Invoke(new LobbySelectionResult(
                (LobbySelectionKind)kind,
                requestedId,
                accepted,
                (LobbySelectionError)error));
        }

        private void HandleSelectionChanged()
        {
            AnyStateChanged?.Invoke();
        }
    }
}
