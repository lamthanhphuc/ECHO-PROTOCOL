using EchoProtocol.Networking;
using EchoProtocol.Settings;
using Fusion;
using UnityEngine;
using UnityEngine.UI;

namespace EchoProtocol.UI.HUD
{
    public class HUDHotbar : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private PlayerInventory inventory;
        [SerializeField] private PlayerEnergyCoreCarrier carrier;

        [Header("Normal Slot 1")]
        [SerializeField] private GameObject slot1Container;
        [SerializeField] private Image slot1Icon;
        [SerializeField] private Text slot1NameText;
        [SerializeField] private GameObject slot1LockOverlay;
        [SerializeField] private Text slot1LockText;

        [Header("Normal Slot 2")]
        [SerializeField] private GameObject slot2Container;
        [SerializeField] private Image slot2Icon;
        [SerializeField] private Text slot2NameText;
        [SerializeField] private GameObject slot2LockOverlay;
        [SerializeField] private Text slot2LockText;

        [Header("Team Tool Slot")]
        [SerializeField] private GameObject toolContainer;
        [SerializeField] private Image toolIcon;
        [SerializeField] private Text toolNameText;
        [SerializeField] private Image toolCooldownRadial;
        [SerializeField] private Text toolCooldownText;
        [SerializeField] private GameObject toolLockedOverlay;

        private float _cooldownDuration;
        private float _cooldownTimer;
        private LobbyPlayerState _boundNetworkPlayerState;
        private Text _usesLabel;
        private Text _carryLabel;
        private HUDPurgeIcon _purgeToolIcon;
        private GameObject[] _salvageSlots;
        private Text[] _salvageNames;

        private void OnEnable()
        {
            LobbyPlayerState.AnyStateChanged += RefreshSlots;
        }

        private void OnDisable()
        {
            LobbyPlayerState.AnyStateChanged -= RefreshSlots;
        }

        public void BindInventory(PlayerInventory playerInv, PlayerEnergyCoreCarrier coreCarrier)
        {
            if (inventory != null)
            {
                inventory.InventoryChanged -= RefreshSlots;
            }

            inventory = playerInv;
            carrier = coreCarrier;
            _boundNetworkPlayerState = playerInv != null
                ? playerInv.GetComponentInParent<LobbyPlayerState>()
                : coreCarrier != null
                    ? coreCarrier.GetComponentInParent<LobbyPlayerState>()
                    : null;

            if (inventory != null)
            {
                inventory.InventoryChanged += RefreshSlots;
            }

            RefreshSlots();
        }

        private void OnDestroy()
        {
            if (_carryLabel != null) Destroy(_carryLabel.gameObject);
            if (inventory != null)
            {
                inventory.InventoryChanged -= RefreshSlots;
            }
        }

        private void Start()
        {
            ResolveReferences();
            RefreshSlots();
        }

        private void Update()
        {
            if (EchoProtocol.Salvage.SalvageSite.IsActive) { UpdateSalvage(); return; }
            if (inventory == null
                || carrier == null
                || (IsActiveFusionSession() && !IsValidLocalNetworkPlayer(_boundNetworkPlayerState)))
            {
                ResolveReferences();
            }

            UpdateCooldown();
            UpdateCarryState();
            UpdatePurgeSlots();
        }

        private void UpdatePurgeSlots()
        {
            bool carryingMissionItem = IsCarryingMissionItem();
            int displayed = 0;
            var slots = new[] { slot1Container, slot2Container, toolContainer };
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] == null) continue;
                bool occupied = inventory != null && (i < 2 ? inventory.GetNormalSlot(i) != null : inventory.TeamToolSlot != null);
                if (i == 2 && _boundNetworkPlayerState != null && _boundNetworkPlayerState.Object != null
                    && _boundNetworkPlayerState.Object.IsValid) occupied |= _boundNetworkPlayerState.ToolId > 0;
                if (i == 2 && carryingMissionItem) occupied = false;
                slots[i].SetActive(occupied);
                if (!occupied) continue;
                var rect = slots[i].GetComponent<RectTransform>();
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1,0);
                rect.anchoredPosition = new Vector2(-displayed * 98,0);
                displayed++;
            }
            if (_carryLabel != null) _carryLabel.gameObject.SetActive(false);
            if (toolContainer == null || !toolContainer.activeSelf) return;
            int toolId = inventory != null ? PlayerInventory.ResolveToolId(inventory.TeamToolSlot) : 0;
            if (_boundNetworkPlayerState != null && _boundNetworkPlayerState.Object != null && _boundNetworkPlayerState.Object.IsValid)
                toolId = _boundNetworkPlayerState.ToolId;
            if (_purgeToolIcon == null)
                _purgeToolIcon = HUDPurgePresentation.AddIcon(toolContainer.transform, PurgeIcon.Item, new Vector2(32,-24), HUDPresentationStyle.Ink);
            _purgeToolIcon.Kind = toolId switch
            {
                LobbyPlayerState.FieldScannerToolId => PurgeIcon.Scanner,
                LobbyPlayerState.NoiseMakerToolId => PurgeIcon.NoiseMaker,
                LobbyPlayerState.FirstAidKitToolId => PurgeIcon.Medkit,
                LobbyPlayerState.DoorJammerToolId => PurgeIcon.DoorJammer,
                LobbyPlayerState.CoreStabilizerToolId => PurgeIcon.Stabilizer,
                _ => PurgeIcon.Item
            };
            bool useVector = toolId > 0;
            _purgeToolIcon.gameObject.SetActive(useVector);
            if (toolIcon != null && useVector) toolIcon.gameObject.SetActive(false);
        }

        private void ResolveReferences()
        {
            var playerStates = FindObjectsByType<LobbyPlayerState>(FindObjectsInactive.Exclude);
            for (var i = 0; i < playerStates.Length; i++)
            {
                var state = playerStates[i];
                if (IsValidLocalNetworkPlayer(state))
                {
                    BindInventory(
                        state.GetComponentInChildren<PlayerInventory>(true),
                        state.GetComponentInChildren<PlayerEnergyCoreCarrier>(true));
                    return;
                }
            }

            if (IsActiveFusionSession())
            {
                if (inventory != null || carrier != null || _boundNetworkPlayerState != null)
                {
                    BindInventory(null, null);
                }
                return;
            }

            _boundNetworkPlayerState = null;
            if (inventory == null)
            {
                inventory = FindAnyObjectByType<PlayerInventory>();
                if (inventory != null)
                {
                    inventory.InventoryChanged += RefreshSlots;
                }
            }

            if (carrier == null)
            {
                carrier = FindAnyObjectByType<PlayerEnergyCoreCarrier>();
            }
        }

        private static bool IsValidLocalNetworkPlayer(LobbyPlayerState state)
        {
            return state != null
                && state.Object != null
                && state.Object.IsValid
                && state.Runner != null
                && state.Runner.IsRunning
                && state.Object.HasInputAuthority
                && state.IsGameplayPlayer;
        }

        private static bool IsActiveFusionSession()
        {
            var runners = FindObjectsByType<NetworkRunner>(FindObjectsInactive.Exclude);
            for (var i = 0; i < runners.Length; i++)
            {
                if (runners[i] != null && runners[i].IsRunning)
                {
                    return true;
                }
            }

            return false;
        }

        public void TriggerToolCooldown(float durationSeconds)
        {
            _cooldownDuration = Mathf.Max(0.1f, durationSeconds);
            _cooldownTimer = _cooldownDuration;
        }

        private void UpdateCooldown()
        {
            var interactor = inventory != null ? inventory.GetComponent<NetworkPlayerInteractor>() : null;
            if (interactor != null && PlayerInventory.ResolveToolId(inventory.TeamToolSlot) == LobbyPlayerState.CoreStabilizerToolId)
            {
                _cooldownDuration = CoreStabilizerRules.CooldownSeconds;
                _cooldownTimer = interactor.GetCoreStabilizerCooldownRemaining();
            }

            if (_cooldownTimer > 0f)
            {
                _cooldownTimer = Mathf.Max(0f, _cooldownTimer - Time.deltaTime);
                float progress = _cooldownTimer / _cooldownDuration;

                if (toolCooldownRadial != null)
                {
                    toolCooldownRadial.gameObject.SetActive(true);
                    toolCooldownRadial.fillAmount = progress;
                }

                if (toolCooldownText != null)
                {
                    toolCooldownText.gameObject.SetActive(true);
                    int seconds = Mathf.CeilToInt(_cooldownTimer);
                    toolCooldownText.text = GameLanguage.Choose($"Hồi sau {seconds}s", $"Ready in {seconds}s");
                }
            }
            else
            {
                if (toolCooldownRadial != null && toolCooldownRadial.gameObject.activeSelf)
                {
                    toolCooldownRadial.gameObject.SetActive(false);
                }

                if (toolCooldownText != null && toolCooldownText.gameObject.activeSelf)
                {
                    toolCooldownText.gameObject.SetActive(false);
                }
            }
        }

        private bool IsCarryingMissionItem()
        {
            bool networkBound = _boundNetworkPlayerState != null && _boundNetworkPlayerState.Object != null
                && _boundNetworkPlayerState.Object.IsValid;
            bool core = networkBound ? _boundNetworkPlayerState.CarriedCoreId.IsValid : carrier != null && carrier.IsCarrying;
            var player = networkBound ? _boundNetworkPlayerState.gameObject
                : inventory != null ? inventory.gameObject : carrier != null ? carrier.gameObject : null;
            return core || player != null && (EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(player) != null
                || AlienHuntMission.IsCarrying(player));
        }

        private void UpdateCarryState()
        {
            var fuelCell = inventory != null ? EchoProtocol.MatchFlow.Zone3FuelCell.FindCarried(inventory.gameObject) : null;
            bool isCarrying = IsCarryingMissionItem();

            if (slot1LockOverlay != null) slot1LockOverlay.SetActive(isCarrying);
            bool secondSlotDisabled = inventory != null && inventory.ActiveNormalSlotCount < 2;
            if (slot2LockOverlay != null) slot2LockOverlay.SetActive(isCarrying || secondSlotDisabled);
            if (secondSlotDisabled && slot2LockText != null) slot2LockText.text = "×";

            if (isCarrying)
            {
                if (slot1LockText != null) slot1LockText.text = "×";
                if (slot2LockText != null) slot2LockText.text = "×";
            }
            if (_carryLabel == null && slot1Container != null)
            {
                var go = new GameObject("CarriedItemLabel", typeof(RectTransform), typeof(Text));
                go.transform.SetParent(slot1Container.transform.parent, false);
                var rect = (RectTransform)go.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 1f);
                rect.pivot = new Vector2(0.5f, 0f);
                rect.anchoredPosition = new Vector2(0f, 8f);
                rect.sizeDelta = new Vector2(400f, 24f);
                _carryLabel = go.GetComponent<Text>();
                _carryLabel.font = slot1NameText != null ? slot1NameText.font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                _carryLabel.fontSize = 14;
                _carryLabel.alignment = TextAnchor.MiddleCenter;
                _carryLabel.color = HUDPresentationStyle.Ink;
                _carryLabel.raycastTarget = false;
            }
            if (_carryLabel != null)
            {
                _carryLabel.gameObject.SetActive(isCarrying);
                _carryLabel.text = fuelCell != null
                    ? EchoProtocol.Settings.GameLanguage.Choose("Đang mang pin nhiên liệu", "Carrying a fuel cell")
                    : EchoProtocol.Settings.GameLanguage.Choose("Đang mang lõi năng lượng", "Carrying an energy core");
            }

            if (toolLockedOverlay != null)
            {
                bool toolLocked = (inventory != null && inventory.IsTeamToolLocked) || isCarrying;
                toolLockedOverlay.SetActive(toolLocked);
            }
        }

        public void RefreshSlots()
        {
            if (EchoProtocol.Salvage.SalvageSite.IsActive) return;
            try
            {
                if (_usesLabel != null) _usesLabel.gameObject.SetActive(false);
                if (inventory == null)
                {
                    UpdateSlotView(null, slot1Icon, slot1NameText, "Trống");
                    UpdateSlotView(null, slot2Icon, slot2NameText, "Trống");
                }

                // Slot 1
                InventoryItemDefinition item1 =
                    inventory != null ? inventory.GetNormalSlot(0) : null;
                UpdateSlotView(item1, slot1Icon, slot1NameText, "Trống");

                // Slot 2
                InventoryItemDefinition item2 =
                    inventory != null ? inventory.GetNormalSlot(1) : null;
                UpdateSlotView(item2, slot2Icon, slot2NameText, "Trống");

                // Team Tool Slot
                InventoryItemDefinition toolItem =
                    inventory != null ? inventory.TeamToolSlot : null;
                int networkToolId = _boundNetworkPlayerState != null
                    ? _boundNetworkPlayerState.ToolId
                    : 0;
                var lifeState = inventory != null
                    ? inventory.GetComponent<NetworkPlayerLifeState>()
                    : _boundNetworkPlayerState != null
                        ? _boundNetworkPlayerState.GetComponent<NetworkPlayerLifeState>()
                        : null;
                bool godMode = lifeState != null && lifeState.DebugGodModeBypassesToolRules;

                UpdateSlotView(toolItem, toolIcon, toolNameText, "Trống", isTeamTool: true);

                if (godMode
                    && toolNameText != null
                    && networkToolId > 0)
                {
                    toolNameText.text =
                        "<color=#FFD54F>GOD</color> "
                        + DebugToolName(networkToolId)
                        + " <color=#00E5FF>∞</color>";
                }
                else if (toolItem != null
                         && toolNameText != null
                         && _boundNetworkPlayerState != null
                         && (networkToolId == LobbyPlayerState.NoiseMakerToolId
                             || networkToolId == LobbyPlayerState.DoorJammerToolId
                             || networkToolId == LobbyPlayerState.FirstAidKitToolId))
                {
                    toolNameText.text =
                        EchoProtocol.Settings.GameLanguage.TeamToolName(networkToolId);
                    if (_usesLabel == null && toolContainer != null)
                    {
                        var go = new GameObject("RemainingUses", typeof(RectTransform), typeof(Text));
                        go.transform.SetParent(toolContainer.transform, false);
                        var rect = go.GetComponent<RectTransform>();
                        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0.5f);
                        rect.anchoredPosition = new Vector2(-6f, -14f);
                        rect.sizeDelta = new Vector2(90f, 18f);
                        _usesLabel = go.GetComponent<Text>();
                        _usesLabel.font = toolNameText.font;
                        _usesLabel.fontSize = 12;
                        _usesLabel.color = HUDPresentationStyle.Ink;
                        _usesLabel.alignment = TextAnchor.MiddleRight;
                        _usesLabel.raycastTarget = false;
                    }
                    if (_usesLabel != null)
                    {
                        _usesLabel.gameObject.SetActive(true);
                        int uses = networkToolId == LobbyPlayerState.FirstAidKitToolId
                            ? 1 : _boundNetworkPlayerState.TeamToolUsesRemaining;
                        _usesLabel.text = GameLanguage.Choose($"Còn {uses} lượt", $"{uses} left");
                    }
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[HUDHotbar] RefreshSlots exception: {ex.Message}");
            }
        }

        private static string DebugToolName(int toolId)
        {
            switch (toolId)
            {
                case LobbyPlayerState.FieldScannerToolId:
                    return "Field Scanner";
                case LobbyPlayerState.NoiseMakerToolId:
                    return "Noise Maker";
                case LobbyPlayerState.FirstAidKitToolId:
                    return "First Aid Kit";
                case LobbyPlayerState.DoorJammerToolId:
                    return "Door Jammer";
                case LobbyPlayerState.CoreStabilizerToolId:
                    return "Core Stabilizer";
                default:
                    return "Team Tool";
            }
        }

        private void UpdateSlotView(InventoryItemDefinition item, Image icon, Text nameLabel, string emptyLabel, bool isTeamTool = false)
        {
            try
            {
                if (icon != null)
                {
                    bool fallback = item != null && item.Icon == null;
                    var vector = icon.GetComponentInChildren<HUDPurgeIcon>(true);
                    if (fallback && vector == null)
                    {
                        var graphic = new GameObject("Fallback Icon", typeof(RectTransform), typeof(HUDPurgeIcon));
                        var rect = (RectTransform)graphic.transform;
                        rect.SetParent(icon.rectTransform, false);
                        rect.anchorMin = Vector2.zero;
                        rect.anchorMax = Vector2.one;
                        rect.offsetMin = rect.offsetMax = Vector2.zero;
                        vector = graphic.GetComponent<HUDPurgeIcon>();
                        vector.raycastTarget = false;
                        vector.color = HUDPresentationStyle.Ink;
                    }
                    if (vector != null) vector.enabled = fallback;
                    if (fallback)
                    {
                        string id = item.ItemId.ToLowerInvariant();
                        vector.Kind = item.ItemType == InventoryItemType.EnergyCore ? PurgeIcon.Core
                            : id.Contains("fuel") ? PurgeIcon.Fuel
                            : id.Contains("aid") || id.Contains("med") ? PurgeIcon.Medkit
                            : id.Contains("scanner") ? PurgeIcon.Scanner
                            : id.Contains("noise") ? PurgeIcon.NoiseMaker
                            : id.Contains("jammer") ? PurgeIcon.DoorJammer
                            : id.Contains("stabiliz") ? PurgeIcon.Stabilizer : PurgeIcon.Item;
                    }
                    icon.enabled = !fallback;
                }
                if (item != null)
                {
                    if (icon != null)
                    {
                        icon.gameObject.SetActive(true);
                        if (item.Icon != null)
                        {
                            icon.sprite = item.Icon;
                            icon.color = Color.white;
                        }
                        else
                        {
                            icon.sprite = HUDTextureUtility.InventoryFallback(item.ItemType == InventoryItemType.EnergyCore);
                            icon.color = item.ItemType == InventoryItemType.EnergyCore
                                ? HUDPresentationStyle.Accent
                                : HUDPresentationStyle.Muted;
                        }
                    }

                    if (nameLabel != null)
                    {
                        nameLabel.text = ShortName(item.DisplayName);
                    }
                }
                else
                {
                    if (icon != null) icon.gameObject.SetActive(false);
                    if (nameLabel != null) nameLabel.text = $"<color=#9AA5A3>{emptyLabel}</color>";
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[HUDHotbar] UpdateSlotView exception: {ex.Message}");
            }
        }

        private void UpdateSalvage()
        {
            var run = EchoProtocol.Salvage.SalvageRunState.Instance;
            if (run == null || run.Object == null || !run.Object.IsValid) return;
            int seat = run.Seat(run.Runner.LocalPlayer); if (seat < 0 || slot1Container == null || slot2Container == null || toolContainer == null) return;
            if (_salvageSlots == null)
            {
                _salvageSlots = new[] { slot1Container, slot2Container,
                    Instantiate(slot1Container, slot1Container.transform.parent), Instantiate(slot2Container, slot2Container.transform.parent), toolContainer };
                _salvageNames = new Text[5];
                for (int i = 0; i < 5; i++)
                {
                    var sourceName = i == 4 ? toolNameText : i % 2 == 0 ? slot1NameText : slot2NameText;
                    _salvageNames[i] = i < 2 ? sourceName : i == 4 ? toolNameText
                        : sourceName != null ? _salvageSlots[i].transform.Find(sourceName.transform.name)?.GetComponent<Text>() : null;
                    if (_salvageNames[i] == null)
                    {
                        var labels = _salvageSlots[i].GetComponentsInChildren<Text>(true);
                        foreach (var label in labels) if (label.name.IndexOf("Name", System.StringComparison.OrdinalIgnoreCase) >= 0) _salvageNames[i] = label;
                    }
                    foreach (var image in _salvageSlots[i].GetComponentsInChildren<Image>(true))
                        if (image.name.Contains("Icon") || image.name.Contains("Lock") || image.name.Contains("Cooldown")) image.gameObject.SetActive(false);
                    foreach (var label in _salvageSlots[i].GetComponentsInChildren<Text>(true)) label.gameObject.SetActive(label == _salvageNames[i]);
                }
            }
            for (int i = 0; i < 5; i++)
            {
                var root = _salvageSlots[i]; root.SetActive(true);
                var rect = root.GetComponent<RectTransform>(); rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1,0);
                rect.anchoredPosition = new Vector2(-(4-i)*132,0); rect.sizeDelta = new Vector2(126,94);
                var label = _salvageNames[i]; if (label == null) continue;
                var labelRect = label.rectTransform; labelRect.anchorMin = Vector2.zero; labelRect.anchorMax = Vector2.one;
                labelRect.offsetMin = new Vector2(7,7); labelRect.offsetMax = new Vector2(-7,-7);
                label.alignment = TextAnchor.MiddleCenter; label.fontSize = 12; label.color = HUDPresentationStyle.Ink;
                if (i < 4)
                {
                    int index = run.HeldIndex(seat, i); string text = GameLanguage.Choose("Trống", "Empty");
                    if (index >= 0) { var c = run.Cargo(index); var type = EchoProtocol.Salvage.SalvageLedger.Types[c.Definition];
                        text = c.Slot != i ? GameLanguage.Choose("CHIẾM 2 Ô", "USES 2 SLOTS") : $"{type.DisplayName}\n$ {c.Value:N0} • {c.Integrity}%"; }
                    label.text = $"[{i+1}]\n{text}";
                    label.color = run.Crew[seat].Selected == i ? HUDPresentationStyle.Accent : HUDPresentationStyle.Muted;
                }
                else
                {
                    int tool = run.Crew[seat].Tool;
                    int uses = run.Crew[seat].Uses;
                    string name = EchoProtocol.Salvage.SalvageHUD.EquipmentName(tool == 3 && uses > 1 ? 5 : tool);
                    label.text = GameLanguage.Choose("[5] TRANG BỊ", "[5] EQUIPMENT") + "\n" + name + (uses > 0 ? $" • {uses}" : "");
                    label.color = run.Crew[seat].Selected == 4 ? HUDPresentationStyle.Accent : HUDPresentationStyle.Muted;
                }
            }
            if (_carryLabel != null) _carryLabel.gameObject.SetActive(false);
        }

        private static string ShortName(string value)
        {
            return string.IsNullOrEmpty(value) || value.Length <= 24 ? value : value.Substring(0, 23).TrimEnd() + "…";
        }
    }
}
