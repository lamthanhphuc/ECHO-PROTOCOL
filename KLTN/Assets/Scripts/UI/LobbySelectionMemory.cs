using System.Collections;
using EchoProtocol.Auth;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Authority;
using EchoProtocol.UI.MainMenu;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EchoProtocol.UI
{
    public sealed class LobbySelectionMemory : MonoBehaviour
    {
        [System.Serializable]
        private sealed class Selection { public int Character, Outfit, Pet, Skin, Tool; }
        [System.Serializable] private sealed class CloudReply { public bool success; public CloudLoadout data; }
        [System.Serializable] private sealed class CloudItem { public string itemId, slotId; }
        [System.Serializable] private sealed class CloudLoadout
        {
            public long revision;
            public CloudItem character, outfit, pet, petSkin;
            public CloudItem[] teamTools;
        }

        private const string LoadoutEndpoint = "/api/inventory/loadout";
        private long? _cloudRevision;
        private bool _cloudSaving;
        private bool _hasAcceptedChange;
        private bool _hasChangedTool;
        private string _cloudToolId;
        private string _lastSynced;

        public static string Key(string setting) => "Echo.Lobby." + (string.IsNullOrEmpty(AuthSession.CurrentUserId) ? "guest" : AuthSession.CurrentUserId) + "." + setting;
        public static int Read(string setting, int fallback) => PlayerPrefs.GetInt(Key(setting), fallback);
        public static void Write(string setting, int value) { PlayerPrefs.SetInt(Key(setting), value); PlayerPrefs.Save(); }
        private LobbyPlayerState _state;
        private string _last, _key;
        private bool _restored;
        private float _nextSave;
        public enum SyncStatus { Complete, Syncing, TimedOut }

        private SyncStatus _syncStatus = SyncStatus.Syncing;
        private bool _preserveMigratedSelection;
        private const float LobbyConfirmationTimeoutSeconds = 15f;
        private const float RestoreTimeoutSeconds = 6f;
        private const float CloudTimeoutSeconds = 3f;

        public static SyncStatus GetSyncStatus(LobbyPlayerState player) =>
            player != null && player.TryGetComponent<LobbySelectionMemory>(out var memory)
            && memory.isActiveAndEnabled ? memory._syncStatus : SyncStatus.Complete;

        public static bool IsRestoring(LobbyPlayerState player) => GetSyncStatus(player) != SyncStatus.Complete;

        public static bool Retry(LobbyPlayerState player)
        {
            if (GetSyncStatus(player) != SyncStatus.TimedOut
                || !player.TryGetComponent<LobbySelectionMemory>(out var memory)) return false;

            memory._syncStatus = SyncStatus.Syncing;
            if (!player.HasVerifiedBackendIdentity)
                MatchAuthorityRuntime.Instance?.TrySubmitLocalIdentity(player, force: true);
            memory.StartCoroutine(memory.Restore());
            return true;
        }

        public static string ActionLabel(SyncStatus status) => status switch
        {
            SyncStatus.Syncing => Settings.GameLanguage.Choose("ĐANG ĐỒNG BỘ TRANG BỊ…", "SYNCING LOADOUT…"),
            SyncStatus.TimedOut => Settings.GameLanguage.Choose("THỬ LẠI ĐỒNG BỘ", "RETRY SYNC"),
            _ => null
        };

        private void OnEnable() => LobbyPlayerState.LocalSelectionRequestCompleted += SelectionCompleted;
        private void OnDisable() => LobbyPlayerState.LocalSelectionRequestCompleted -= SelectionCompleted;
        private void SelectionCompleted(LobbySelectionResult result)
        {
            if (_syncStatus != SyncStatus.Complete || (!result.Accepted && result.Error != LobbySelectionError.ToolEntitlementExpired)
                || result.Kind == LobbySelectionKind.Team) return;
            _restored = true;
            _hasAcceptedChange = true;
            if (result.Kind == LobbySelectionKind.Tool) _hasChangedTool = true;
        }

        private IEnumerator Start()
        {
            _state = GetComponent<LobbyPlayerState>();
            yield return Restore();
        }

        private IEnumerator Restore()
        {
            try
            {
                yield return RestoreSelection();
            }
            finally
            {
                if (_syncStatus == SyncStatus.Syncing) _syncStatus = SyncStatus.Complete;
            }
        }

        private IEnumerator RestoreSelection()
        {
            // Fusion can spawn the local player before the Lobby scene is active.
            float confirmationDeadline = Time.unscaledTime + LobbyConfirmationTimeoutSeconds;
            _preserveMigratedSelection |= NetworkBootstrap.IsHostMigrationReconciliationPending;
            while (HasLocalLobbyPlayer() && (!Valid()
                || _state.Runner == null || !_state.Runner.TryGetPlayerObject(_state.Object.InputAuthority, out var registered)
                || registered != _state.Object || !_state.HasVerifiedBackendIdentity
                || NetworkBootstrap.IsHostMigrationReconciliationPending
                || NetworkBootstrap.Instance?.ReconnectIdentityPending == true))
            {
                _preserveMigratedSelection |= NetworkBootstrap.IsHostMigrationReconciliationPending;
                if (Time.unscaledTime >= confirmationDeadline)
                {
                    _syncStatus = SyncStatus.TimedOut;
                    GameUIFeedback.Instance?.Toast(Settings.GameLanguage.Choose(
                        "Phòng chưa xác nhận người chơi hoặc chủ phòng. Chọn Thử lại đồng bộ.",
                        "The room has not confirmed the player or host. Select Retry Sync."));
                    yield break;
                }
                yield return null;
            }
            if (!Valid()) yield break;

            float deadline = Time.unscaledTime + RestoreTimeoutSeconds;
            _key = Key("equipment");
            _last = PlayerPrefs.GetString(_key, "");
            if (_preserveMigratedSelection) { _restored = true; yield break; }
            Selection saved = null;
            var client = AuthRuntime.EnsureExists()?.Client;
            if (client != null)
            {
                bool completed = false;
                CloudLoadout cloud = null;
                client.GetJson<CloudReply>(LoadoutEndpoint, true, result =>
                {
                    if (result.IsSuccess && result.Data?.success == true) cloud = result.Data.data;
                    completed = true;
                });
                float waitUntil = Mathf.Min(deadline, Time.unscaledTime + CloudTimeoutSeconds);
                while (Valid() && !completed && Time.unscaledTime < waitUntil) yield return null;
                if (!Valid() || Time.unscaledTime >= deadline || _key != Key("equipment")) yield break;
                if (cloud != null)
                {
                    _cloudRevision = cloud.revision;
                    _cloudToolId = FindPrimaryToolId(cloud);
                    if (cloud.revision > 0 || cloud.character != null || cloud.teamTools?.Length > 0)
                        saved = DecodeCloud(cloud);
                }
            }
            if (saved == null && _last.Length > 0)
            {
                try { saved = JsonUtility.FromJson<Selection>(_last); } catch (System.ArgumentException) { }
            }
            if (saved != null) {
                    // Use normal validated selection requests on the registered player.
                    if (_state.CharacterId != saved.Character) _state.RequestCharacter(saved.Character);
                    if (_state.PetId != saved.Pet) _state.RequestPet(saved.Pet);
                    while (Valid() && Time.unscaledTime < deadline && (_state.CharacterId != saved.Character || _state.PetId != saved.Pet)) yield return null;
                    if (!Valid() || Time.unscaledTime >= deadline) yield break;
                    if (_state.CharacterId == saved.Character) _state.RequestCharacterOutfit(saved.Outfit);
                    if (_state.PetId == saved.Pet && saved.Pet != 0) _state.RequestPetSkin(saved.Skin);
                    if (_state.ToolId != saved.Tool) _state.RequestTool(saved.Tool);
                    // Let remote authority confirm or reject the saved equipment before capturing a new snapshot.
                    while (Valid() && Time.unscaledTime < deadline
                        && (_state.CharacterOutfitId != saved.Outfit || _state.PetSkinId != saved.Skin || _state.ToolId != saved.Tool)) yield return null;
                    if (!Valid() || Time.unscaledTime >= deadline) yield break;
                    if (_state.CharacterId != saved.Character || _state.PetId != saved.Pet
                        || _state.CharacterOutfitId != saved.Outfit || _state.PetSkinId != saved.Skin
                        || _state.ToolId != saved.Tool)
                    {
                        // Preserve the saved choice on rejection/timeout. A later explicit
                        // accepted selection can establish a new saved snapshot.
                        yield break;
                    }
            }
            _restored = true;
        }

        private static Selection DecodeCloud(CloudLoadout cloud)
        {
            var selection = new Selection();
            if (CharacterShopAssets.TryGetByItemId(cloud.character?.itemId, out var character))
                selection.Character = character.CharacterId;
            if (!string.IsNullOrEmpty(cloud.outfit?.itemId))
                foreach (var outfit in CharacterOutfitShopAssets.Items)
                    if (outfit.CharacterId == selection.Character && outfit.ItemId == cloud.outfit.itemId)
                        selection.Outfit = outfit.OutfitId;
            if (PetShopAssets.TryGetPetByItemId(cloud.pet?.itemId, out var pet)) selection.Pet = pet.PetId;
            if (PetShopAssets.TryGetSkinByItemId(cloud.petSkin?.itemId, out var skin) && skin.PetId == selection.Pet)
                selection.Skin = skin.SkinId;
            if (TeamToolShopAssets.TryGetByItemId(FindPrimaryToolId(cloud), out var tool))
                selection.Tool = tool.ToolId;
            return selection;
        }

        private static string FindPrimaryToolId(CloudLoadout cloud)
        {
            foreach (var entry in cloud.teamTools ?? System.Array.Empty<CloudItem>())
                if (entry?.slotId == "TEAM_TOOL_1") return entry.itemId;
            return null;
        }

        private bool HasLocalLobbyPlayer() => _state != null && _state.HasSpawnedState && _state.Object != null
            && _state.Object.IsValid && _state.Object.HasInputAuthority && !_state.IsGameplayPlayer;
        private bool Valid() => HasLocalLobbyPlayer() && SceneManager.GetActiveScene().name == "Lobby";
        private void Update()
        {
            if (!_restored || !Valid() || Time.unscaledTime < _nextSave) return;
            _nextSave = Time.unscaledTime + .25f;
            SaveCurrent();
        }
        private void SaveCurrent()
        {
            if (!_restored || !Valid() || _key != Key("equipment")) return;
            if (string.IsNullOrEmpty(_key)) _key = Key("equipment");
            var selection = new Selection { Character=_state.CharacterId, Outfit=_state.CharacterOutfitId, Pet=_state.PetId, Skin=_state.PetSkinId, Tool=_state.ToolId };
            string snapshot = JsonUtility.ToJson(selection);
            if (snapshot != _last)
            {
                _last = snapshot;
                PlayerPrefs.SetString(_key, snapshot);
                PlayerPrefs.Save();
            }
            if (_hasAcceptedChange && !_cloudSaving && _cloudRevision.HasValue && snapshot != _lastSynced)
                SaveCloud(selection, snapshot);
        }
        private void SaveCloud(Selection selection, string snapshot)
        {
            var client = AuthRuntime.EnsureExists()?.Client;
            if (client == null) return;
            CharacterShopAssets.TryGetByCharacterId(selection.Character, out var character);
            CharacterOutfitShopAssets.TryGet(selection.Character, selection.Outfit, out var outfit);
            PetShopAssets.TryGetPet(selection.Pet, out var pet);
            PetShopAssets.TryGetSkin(selection.Pet, selection.Skin, out var skin);
            TeamToolShopAssets.TryGetByToolId(selection.Tool, out var tool);
            string json = JsonConvert.SerializeObject(new
            {
                expectedRevision = _cloudRevision.Value,
                characterId = character.ItemId,
                outfitId = outfit.ItemId,
                petId = pet.ItemId,
                petSkinId = skin.ItemId,
                // Room uniqueness can reject a preferred tool already claimed by a teammate.
                teamToolId = _hasChangedTool || _cloudRevision.Value == 0 ? tool.ItemId : _cloudToolId
            });
            _cloudSaving = true;
            string account = AuthSession.CurrentUserId;
            client.PostRawJson<CloudReply>(LoadoutEndpoint + "/preferred", json, true, result =>
            {
                if (this == null || account != AuthSession.CurrentUserId) return;
                _cloudSaving = false;
                if (result.IsSuccess && result.Data?.success == true && result.Data.data != null)
                {
                    _cloudRevision = result.Data.data.revision;
                    _cloudToolId = FindPrimaryToolId(result.Data.data);
                    _lastSynced = snapshot;
                    return;
                }
                // A later lobby reads the latest account revision. Never replace
                // another device's confirmed choice with a stale local snapshot.
                _cloudRevision = null;
                GameUIFeedback.Instance?.Toast(Settings.GameLanguage.Choose(
                    "Đã giữ trang bị trên máy này. Chưa đồng bộ được với tài khoản.",
                    "Equipment kept on this device. Account sync did not complete."));
            });
        }

        public static void SaveBeforeLeaving()
        {
            foreach (var memory in Object.FindObjectsByType<LobbySelectionMemory>(FindObjectsSortMode.None))
                memory.SaveCurrent();
        }
    }
}
