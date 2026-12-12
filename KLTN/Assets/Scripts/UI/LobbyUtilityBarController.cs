using EchoProtocol.Auth;
using EchoProtocol.Profile;
using EchoProtocol.UI.MainMenu;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EchoProtocol.UI
{
    [DisallowMultipleComponent]
    public sealed class LobbyUtilityBarController : MonoBehaviour
    {
        [SerializeField] private TMP_Text creditsText;

        [SerializeField] private Button creditsButton;
        [SerializeField] private Button shopButton;
        [SerializeField] private Button webButton;

        [SerializeField] private TeamToolShopPanel storePanel;

        [SerializeField]
        private string topUpWebUrl =
            "https://web.3.1.238.6.sslip.io/topup";

        [SerializeField]
        private string webUrl =
            "https://web.3.1.238.6.sslip.io/";

        private float _nextRefreshAt;
        private Vector2Int _lastScreenSize;
        private Rect _lastSafeArea;
        private Button _profileButton;
        private Button _settingsButton;
        private Text _creditsAmount;


        public void Configure(
            TMP_Text amountText,
            Button credits,
            Button shop,
            Button web,
            TeamToolShopPanel store)
        {
            creditsText = amountText;

            creditsButton = credits;
            shopButton = shop;
            webButton = web;

            storePanel = store;
        }


        private void OnEnable()
        {
            if (shopButton != null) shopButton.gameObject.SetActive(false);
            EnsureCreditsTypography();
            UtilityBarStyle.Lobby(transform as RectTransform);
            // ReferenceShade spans the toolbar area and belongs behind the toolbar.
            var content = transform.parent.Find("PreMatchContent");
            if (content != null && transform.GetSiblingIndex() < content.GetSiblingIndex())
                transform.SetSiblingIndex(content.GetSiblingIndex());
            _profileButton = transform.Find("ProfileButton")?.GetComponent<Button>();
            _settingsButton = transform.Find("SettingsButton")?.GetComponent<Button>();
            var canvas = GetComponentInParent<Canvas>();
            MainMenuLeaderboardController.Install(canvas,
                transform.Find("LeaderboardButton")?.GetComponent<Button>());
            EventGiftOverlay.Install(canvas, transform as RectTransform, webUrl,
                () => AuthRuntime.EnsureExists()?.PlayerProfileService?.GetCurrentProfile(_ =>
                {
                    if (this != null) RefreshCredits();
                }));
            if (creditsButton != null)
                creditsButton.onClick.AddListener(OpenTopUp);
            if (_profileButton != null)
                _profileButton.onClick.AddListener(OpenProfile);
            if (_settingsButton != null)
                _settingsButton.onClick.AddListener(OpenSettings);

            if (webButton != null)
                webButton.onClick.AddListener(OpenWebsite);

            RefreshCredits();
        }


        private void OnDisable()
        {
            if (creditsButton != null)
                creditsButton.onClick.RemoveListener(OpenTopUp);
            if (_profileButton != null)
                _profileButton.onClick.RemoveListener(OpenProfile);
            if (_settingsButton != null)
                _settingsButton.onClick.RemoveListener(OpenSettings);

            if (webButton != null)
                webButton.onClick.RemoveListener(OpenWebsite);
        }


        private void Update()
        {
            if (_lastScreenSize.x != Screen.width || _lastScreenSize.y != Screen.height
                || !_lastSafeArea.Equals(Screen.safeArea))
            {
                UtilityBarStyle.PositionAtSafeTopRight(transform as RectTransform,
                    UtilityBarStyle.ToolbarWidth);
                _lastScreenSize = new Vector2Int(Screen.width, Screen.height);
                _lastSafeArea = Screen.safeArea;
            }
            if (Time.unscaledTime < _nextRefreshAt)
                return;

            _nextRefreshAt =
                Time.unscaledTime + 1f;

            RefreshCredits();
        }


        private void EnsureCreditsTypography()
        {
            if (_creditsAmount != null || creditsButton == null || creditsText == null) return;
            foreach (var original in creditsButton.GetComponentsInChildren<TMP_Text>(true))
            {
                var label = new GameObject(original.name + "Legacy", typeof(RectTransform), typeof(Text))
                    .GetComponent<Text>();
                label.transform.SetParent(original.transform.parent, false);
                label.text = original.text;
                label.raycastTarget = false;
                label.verticalOverflow = VerticalWrapMode.Overflow;
                original.enabled = false;
                if (original == creditsText) _creditsAmount = label;
            }
        }

        public void RefreshCredits()
        {
            UtilityBarStyle.RefreshCreditsLabel(creditsButton != null
                ? creditsButton.transform as RectTransform : null);
            if (creditsText == null)
                return;

            int balance =
                PlayerProfileSession.HasProfile
                    ? PlayerProfileSession.WalletBalance
                    : AuthSession.WalletBalance;

            creditsText.text = $"{balance:N0}";
            if (_creditsAmount != null)
                _creditsAmount.text = creditsText.text;
        }


        internal void OpenTopUp()
        {
            if (!string.IsNullOrWhiteSpace(
                    topUpWebUrl))
            {
                Application.OpenURL(
                    topUpWebUrl);
            }
        }


        public void OpenWebsite()
        {
            if (!string.IsNullOrWhiteSpace(
                    webUrl))
            {
                Application.OpenURL(
                    webUrl);
            }
        }

        private void OpenProfile()
        {
            UtilityProfileOverlay.Open(GetComponentInParent<Canvas>());
        }

        private void OpenSettings()
        {
            EchoProtocol.Voice.VoiceManager.EnsureExists();
            EchoProtocol.Voice.VoiceManager.Instance
                .GetComponent<EchoProtocol.Voice.VoiceSettingsPanel>()?.OpenFromMainMenu();
        }


    }
}
