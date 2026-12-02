using EchoProtocol.Settings;
using static EchoProtocol.Settings.GameLanguage;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using EchoProtocol.Networking;

namespace EchoProtocol.UI.HUD
{
    public class HUDInteractionPrompt : MonoBehaviour
    {
        [Header("References")]
        [SerializeField] private PlayerInteraction playerInteraction;
        [SerializeField] private NetworkPlayerInteractor networkPlayerInteractor;
        [SerializeField] private CanvasGroup promptCanvasGroup;
        [SerializeField] private Image promptBackgroundPlate;
        [SerializeField] private Text promptText;
        [SerializeField] private TMP_Text promptTmp;
        [SerializeField] private GameObject holdProgressContainer;
        [SerializeField] private Image holdProgressRing;
        [SerializeField] private Text holdProgressText;
        [SerializeField] private TMP_Text holdProgressTmp;

        [Header("Settings")]
        [SerializeField] private float fadeSpeed = 14f;
        [SerializeField] private Color normalPromptColor = new Color(0f, 0.9f, 1f, 1f);
        [SerializeField] private Color holdPromptColor = new Color(1f, 0.7f, 0.1f, 1f);

        private float _targetAlpha;
        private bool _completedTriggered;
        private GameObject _keyBadge;
        private Text _keyText;
        private HUDPurgeIcon _purgeIcon;

        internal void SuppressForPurgeFrame() => HidePromptImmediate();

        public void BindInteraction(PlayerInteraction interaction)
        {
            playerInteraction = interaction;
        }

        private void Awake()
        {
            if (promptCanvasGroup == null)
            {
                promptCanvasGroup = GetComponent<CanvasGroup>();
                if (promptCanvasGroup == null)
                {
                    promptCanvasGroup = gameObject.AddComponent<CanvasGroup>();
                }
            }

            if (promptCanvasGroup != null)
            {
                promptCanvasGroup.alpha = 0f;
                promptCanvasGroup.interactable = false;
                promptCanvasGroup.blocksRaycasts = false;
            }

            ResolveComponents();
            var badge = transform.Find("KeyBadge");
            if (badge != null)
            {
                _keyBadge = badge.gameObject;
                _keyText = badge.GetComponentInChildren<Text>(true);
            }
            normalPromptColor = HUDPresentationStyle.Ink;
            holdPromptColor = HUDPresentationStyle.Accent;
        }

        private void ResolveComponents()
        {
            if (promptTmp == null && promptText != null)
            {
                promptTmp = promptText.GetComponent<TMP_Text>();
            }
            if (holdProgressTmp == null && holdProgressText != null)
            {
                holdProgressTmp = holdProgressText.GetComponent<TMP_Text>();
            }
            if (promptBackgroundPlate == null)
            {
                // Find background plate if present
                var images = GetComponentsInChildren<Image>(true);
                for (int i = 0; i < images.Length; i++)
                {
                    if (images[i] != holdProgressRing && images[i].gameObject != gameObject)
                    {
                        promptBackgroundPlate = images[i];
                        break;
                    }
                }
            }

            if (promptBackgroundPlate != null)
            {
                // Ensure good contrast background plate
                Color plateColor = promptBackgroundPlate.color;
                if (plateColor.a < 0.6f)
                {
                    plateColor.a = 0.85f;
                    promptBackgroundPlate.color = plateColor;
                }
            }
        }

        private void Update()
        {
            var salvage = EchoProtocol.Salvage.SalvageRunState.Instance;
            if (EchoProtocol.Salvage.SalvageSite.IsActive && salvage != null && salvage.Object != null && salvage.Object.IsValid
                && salvage.PhysicsHeldIndex(salvage.Seat(salvage.Runner.LocalPlayer)) >= 0)
            {
                HidePromptImmediate();
                return;
            }
            if (HUDPurgePresentation.IsPurgeScene && PlayerInteractionControlLock.HasModal)
            {
                HidePromptImmediate();
                return;
            }
            if ((playerInteraction != null && playerInteraction.IsInteractionPromptSuppressed)
                || (networkPlayerInteractor != null && networkPlayerInteractor.IsInteractionPromptSuppressed))
            {
                HidePromptImmediate();
                return;
            }

            if (TryGetNetworkPrompt(
                    out var networkPrompt,
                    out var networkIsHold,
                    out var networkProgress01,
                    out var showInteractKey))
            {
                ShowPrompt(
                    networkPrompt,
                    networkIsHold,
                    networkProgress01,
                    showInteractKey);
                return;
            }

            if (playerInteraction == null)
            {
                playerInteraction = FindAnyObjectByType<PlayerInteraction>();
                if (playerInteraction == null)
                {
                    SetAlpha(0f);
                    return;
                }
            }

            IInteractable interactable = playerInteraction.CurrentInteractable;
            string prompt = playerInteraction.CurrentPrompt;

            if (interactable == null || string.IsNullOrWhiteSpace(prompt))
            {
                HidePrompt();
                return;
            }

            // Check if hold interactable
            bool isHold = false;
            float progress01 = 0f;

            if (interactable is IHoldInteractable holdInteractable && holdInteractable.RequiresHold)
            {
                isHold = true;
            }

            if (interactable is SecurityTerminalDownload terminal)
            {
                progress01 = terminal.Progress01;
            }
            else if (interactable is EchoProtocol.Networking.Zone3ChargeStation charge)
            {
                isHold = true;
                progress01 = charge.Progress01;
            }
            else if (interactable is PlayerReviveInteractable revive)
            {
                isHold = true;
                progress01 = revive.ReviveProgress01;
            }
            else if (interactable is EchoProtocol.Networking.FloodedChargeInteraction floodedCharge)
            {
                isHold = true;
                progress01 = floodedCharge.Progress01;
            }
            else if (interactable is EchoProtocol.MatchFlow.Zone3FuelPort fuelPort)
            {
                isHold = true;
                progress01 = fuelPort.Progress01;
            }

            // A furnace can explain a missing ingredient without advertising an unavailable action.
            bool available = !(interactable is AlienHuntFurnace furnace)
                || prompt.Contains("[" + AlienHuntMission.InteractKey + "]");
            ShowPrompt(prompt, isHold, progress01, available);
        }

        private bool TryGetNetworkPrompt(
            out string prompt,
            out bool isHold,
            out float progress01,
            out bool showInteractKey)
        {
            prompt = null;
            isHold = false;
            progress01 = 0f;
            showInteractKey = true;
            if (networkPlayerInteractor == null
                || networkPlayerInteractor.Object == null
                || !networkPlayerInteractor.Object.HasInputAuthority)
            {
                networkPlayerInteractor = FindOwnedNetworkInteractor();
            }

            if (networkPlayerInteractor != null && networkPlayerInteractor.IsInteractionPromptSuppressed)
            {
                return false;
            }

            var candidate = networkPlayerInteractor != null
                ? networkPlayerInteractor.CurrentCandidate
                : null;
            var reviveTarget = networkPlayerInteractor != null
                ? networkPlayerInteractor.CurrentReviveTarget
                : null;
            if (reviveTarget != null && reviveTarget.IsDowned)
            {
                prompt = Choose("cứu đồng đội", "revive teammate");
                isHold = true;
                progress01 = reviveTarget.ReviveProgress01;
                return true;
            }

            if (candidate == null)
            {
                return false;
            }

            if (networkPlayerInteractor.IsTeamToolPickupBlocked)
            {
                prompt =
                    EchoProtocol.Settings.GameLanguage.Choose("Đã có công cụ · [G] Thả để đổi", "Tool equipped · [G] Drop to swap");
                showInteractKey = false;
                return true;
            }

            if (candidate is EchoProtocol.Salvage.SalvageScrap scrap)
            {
                if (scrap.CanGrip)
                {
                    showInteractKey = scrap.CanPocket;
                    var gripHint = EchoProtocol.Settings.GameLanguage.Choose("[Giữ chuột trái]", "[Hold LMB]");
                    prompt = showInteractKey ? scrap.InteractionPrompt + " · " + gripHint
                        : gripHint + "  " + scrap.InteractionPrompt;
                    return true;
                }
                if (!scrap.CanPocket) return false;
            }
            prompt = candidate.InteractionPrompt;
            return !string.IsNullOrWhiteSpace(prompt);
        }

        private static NetworkPlayerInteractor FindOwnedNetworkInteractor()
        {
            foreach (var interactor in FindObjectsByType<NetworkPlayerInteractor>(
                         FindObjectsInactive.Exclude))
            {
                if (interactor.Object != null && interactor.Object.HasInputAuthority)
                {
                    return interactor;
                }
            }

            return null;
        }

        private void ShowPrompt(string prompt, bool isHold, float progress01, bool showInteractKey = true)
        {
            _targetAlpha = 1f;
            if (promptCanvasGroup != null)
            {
                promptCanvasGroup.alpha = Mathf.MoveTowards(
                    promptCanvasGroup.alpha,
                    _targetAlpha,
                    fadeSpeed * Time.deltaTime);
            }

            string keyLabel = GameplayInputSettings.GetKeyLabel(GameplayAction.Interact);

            // Clean existing [E] or [E GIỮ] if present in source prompt
            string cleanPrompt = prompt.Replace("[E GIỮ]", "").Replace("[E]", "").Replace("[E ]", "")
                .Replace("[" + keyLabel + "]", "").Trim();
            bool isSpacefrigateRouteChoice = cleanPrompt.StartsWith("SPACEFRIGATE:", System.StringComparison.Ordinal);
            if (isSpacefrigateRouteChoice)
                cleanPrompt = cleanPrompt.Replace("SPACEFRIGATE:", EchoProtocol.Settings.GameLanguage.Choose("Tàu:", "Ship:"));
            if (!isSpacefrigateRouteChoice) cleanPrompt = Translate(cleanPrompt);
            bool badgeVisible = showInteractKey && !isSpacefrigateRouteChoice;
            if (_keyBadge != null) _keyBadge.SetActive(badgeVisible);
            if (_keyText != null) _keyText.text = keyLabel;
            var labelRect = promptTmp != null ? promptTmp.rectTransform : promptText != null ? promptText.rectTransform : null;
            if (labelRect != null)
            {
                labelRect.anchoredPosition = new Vector2(badgeVisible ? 70f : 16f, -8f);
                labelRect.sizeDelta = new Vector2(badgeVisible ? 388f : 442f, 48f);
            }
            if (HUDPurgePresentation.IsPurgeScene)
            {
                if (_purgeIcon == null)
                    _purgeIcon = HUDPurgePresentation.AddIcon(transform, PurgeIcon.Interact, new Vector2(470,-20), HUDPresentationStyle.Ink);
                var target = playerInteraction != null ? playerInteraction.CurrentInteractable : null;
                var actor = target as AlienHuntActor;
                _purgeIcon.Kind = actor != null ? actor.Kind == HuntKind.Meat ? PurgeIcon.Meat
                    : actor.Kind == HuntKind.Jerrycan ? PurgeIcon.Fuel : PurgeIcon.Alien
                    : target is AlienHuntFurnace ? PurgeIcon.Purge
                    : isHold ? PurgeIcon.Medkit : PurgeIcon.Interact;
                _purgeIcon.gameObject.SetActive(!isHold);
            }
            string formattedText = isHold
                ? EchoProtocol.Settings.GameLanguage.Choose($"Giữ để {cleanPrompt}", $"Hold to {cleanPrompt}")
                : cleanPrompt;
            if (_keyBadge == null && badgeVisible) formattedText = $"[{keyLabel}]  {formattedText}";

            if (!showInteractKey || isSpacefrigateRouteChoice)
            {
                formattedText = isSpacefrigateRouteChoice ? cleanPrompt : Translate(prompt);
            }

            SetText(promptTmp, promptText, formattedText);

            // Update Radial Progress with enhanced feedback
            if (holdProgressContainer != null)
            {
                bool showProgress = isHold && progress01 > 0f;
                holdProgressContainer.SetActive(showProgress);

                if (showProgress)
                {
                    if (holdProgressRing != null)
                    {
                        holdProgressRing.fillAmount = progress01;
                        holdProgressRing.color = HUDPresentationStyle.Accent;
                        holdProgressRing.transform.localScale = Vector3.one;
                    }

                    SetText(holdProgressTmp, holdProgressText, $"{Mathf.RoundToInt(progress01 * 100f)}%");

                    if (progress01 >= 0.99f && !_completedTriggered)
                    {
                        _completedTriggered = true;
                    }
                    else if (progress01 < 0.99f)
                    {
                        _completedTriggered = false;
                    }
                }
            }
        }

        private void HidePrompt()
        {
            _targetAlpha = 0f;
            _completedTriggered = false;
            SetAlpha(Mathf.MoveTowards(
                promptCanvasGroup != null ? promptCanvasGroup.alpha : 0f,
                0f,
                fadeSpeed * Time.deltaTime));

            if (holdProgressContainer != null && holdProgressContainer.activeSelf)
            {
                holdProgressContainer.SetActive(false);
            }
        }

        private void HidePromptImmediate()
        {
            _targetAlpha = 0f;
            _completedTriggered = false;
            SetAlpha(0f);
            if (holdProgressContainer != null && holdProgressContainer.activeSelf)
            {
                holdProgressContainer.SetActive(false);
            }
        }

        private void SetAlpha(float alpha)
        {
            if (promptCanvasGroup != null)
            {
                promptCanvasGroup.alpha = alpha;
            }
        }

        private static void SetText(TMP_Text tmp, Text legacy, string content)
        {
            if (tmp != null) tmp.text = content;
            if (legacy != null) legacy.text = content;
        }
    }
}
