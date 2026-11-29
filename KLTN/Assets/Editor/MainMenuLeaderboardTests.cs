using System.Linq;
using System.Reflection;
using EchoProtocol.UI.MainMenu;
using EchoProtocol.Settings;
using NUnit.Framework;
using TMPro;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace EchoProtocol.UI.Tests
{
    public sealed class MainMenuLeaderboardTests
    {
        private GameObject _canvasObject;
        private MainMenuLeaderboardController _archive;
        private Button _profile;

        [SetUp]
        public void SetUp()
        {
            _canvasObject = new GameObject("MainMenuCanvas",
                typeof(RectTransform), typeof(Canvas));
            var store = new GameObject("StorePanel", typeof(RectTransform));
            store.transform.SetParent(_canvasObject.transform, false);
            var profileObject = new GameObject("ProfileButton",
                typeof(RectTransform), typeof(Image), typeof(Button));
            profileObject.transform.SetParent(store.transform, false);
            var rect = (RectTransform)profileObject.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.anchoredPosition = new Vector2(-54f, -4f);
            rect.sizeDelta = new Vector2(44f, 44f);
            _profile = profileObject.GetComponent<Button>();
            UtilityBarStyle.MainMenu((RectTransform)store.transform);

            var menu = new GameObject("MainMenuPanel",
                typeof(RectTransform), typeof(CanvasGroup));
            menu.transform.SetParent(_canvasObject.transform, false);
            _archive = MainMenuLeaderboardController.Install(
                _canvasObject.GetComponent<Canvas>(), loadRecords: false);
        }

        [TearDown]
        public void TearDown()
        {
            if (_canvasObject != null)
                Object.DestroyImmediate(_canvasObject);
        }

        [Test]
        public void TrophyAlignsRightOfProfileWithoutReplacingProfileButton()
        {
            Assert.That(_archive, Is.Not.Null);
            var trophy = (RectTransform)_archive.TrophyButton.transform;
            var profile = (RectTransform)_profile.transform;
            Assert.That(trophy.parent, Is.EqualTo(profile.parent));
            Assert.That(trophy.anchoredPosition.y,
                Is.EqualTo(profile.anchoredPosition.y));
            Assert.That(trophy.anchoredPosition.x
                - (profile.anchoredPosition.x + profile.rect.width),
                Is.EqualTo(UtilityBarStyle.Gap).Within(0.01f));
            Assert.That(profile.GetComponent<Button>(), Is.SameAs(_profile));
        }

        [Test]
        public void HeaderButtonsUseTheSameRootBackgroundAndIconSize()
        {
            var profileImage = _profile.GetComponent<Image>();
            var trophy = _archive.TrophyButton;
            var trophyImage = trophy.GetComponent<Image>();
            Assert.That(_profile.targetGraphic, Is.SameAs(profileImage));
            Assert.That(trophy.targetGraphic, Is.SameAs(trophyImage));
            Assert.That(trophyImage.color, Is.EqualTo(profileImage.color));
            Assert.That(trophy.GetComponent<Outline>().effectColor,
                Is.EqualTo(_profile.GetComponent<Outline>().effectColor));
            Assert.That(((RectTransform)trophy.transform.Find("TrophyIcon")).sizeDelta,
                Is.EqualTo(((RectTransform)_profile.transform.Find("UtilityIcon")).sizeDelta));

            var legacyBackground = new GameObject("Background",
                typeof(RectTransform), typeof(Image));
            legacyBackground.transform.SetParent(_profile.transform, false);
            _profile.targetGraphic = legacyBackground.GetComponent<Image>();
            UtilityBarStyle.Button(_profile, SettingsIcon.Profile);
            Assert.That(_profile.targetGraphic, Is.SameAs(profileImage));
            Assert.That(legacyBackground.GetComponent<Image>().enabled, Is.False);
        }

        [Test]
        public void CreditsUseBoundedAmountSizingAndFixedLabelSizing()
        {
            var credits = new GameObject("CoinContainer", typeof(RectTransform),
                typeof(Button)).GetComponent<RectTransform>();
            credits.SetParent(_canvasObject.transform, false);
            var amount = new GameObject("CoinAmountText", typeof(RectTransform),
                typeof(Text)).GetComponent<Text>();
            amount.transform.SetParent(credits, false);
            amount.resizeTextForBestFit = true;
            var label = new GameObject("CreditsLabel", typeof(RectTransform),
                typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
            label.transform.SetParent(credits, false);
            label.enableAutoSizing = true;
            var oldBackground = new GameObject("Background", typeof(RectTransform),
                typeof(Image)).GetComponent<Image>();
            oldBackground.transform.SetParent(credits, false);

            UtilityBarStyle.Credits(credits);

            Assert.That(credits.GetComponent<Button>().targetGraphic,
                Is.SameAs(credits.GetComponent<Image>()));
            Assert.That(oldBackground.enabled, Is.False);
            Assert.That(amount.fontSize, Is.EqualTo(18));
            Assert.That(label.fontSize, Is.EqualTo(11));
            Assert.That(amount.resizeTextForBestFit, Is.True);
            Assert.That(amount.resizeTextMinSize, Is.EqualTo(12));
            Assert.That(amount.resizeTextMaxSize, Is.EqualTo(18));
            Assert.That(label.enableAutoSizing, Is.False);
            Assert.That(amount.font, Is.Not.Null);
            Assert.That(label.font, Is.Not.Null);
        }

        [Test]
        public void TrophyOpensOverlayAndBackdropRestoresMenuInput()
        {
            var menu = _canvasObject.transform.Find("MainMenuPanel")
                .GetComponent<CanvasGroup>();
            _archive.TrophyButton.onClick.Invoke();

            Assert.That(_archive.IsOpen, Is.True);
            Assert.That(_archive.OverlayRoot.GetSiblingIndex(),
                Is.EqualTo(_archive.OverlayRoot.parent.childCount - 1));
            Assert.That(_archive.OverlayGroup.blocksRaycasts, Is.True);
            Assert.That(menu.interactable, Is.False);
            Assert.That(menu.blocksRaycasts, Is.False);
            Assert.That(_archive.OverlayRoot.Find("DimBackground")
                .GetComponent<Image>().raycastTarget, Is.True);

            _archive.BackdropButton.onClick.Invoke();

            Assert.That(_archive.IsOpen, Is.False);
            Assert.That(menu.interactable, Is.True);
            Assert.That(menu.blocksRaycasts, Is.True);
        }

        [Test]
        public void LobbyButtonInstallsAndOpensArchiveWithoutMainMenuStorePanel()
        {
            var lobbyCanvas = new GameObject("LobbyCanvas",
                typeof(RectTransform), typeof(Canvas));
            try
            {
                var bar = new GameObject("LobbyUtilityBar", typeof(RectTransform));
                bar.transform.SetParent(lobbyCanvas.transform, false);
                var button = UtilityBarStyle.EnsureButton(bar.transform,
                    "LeaderboardButton", SettingsIcon.Trophy, 242f);
                var archive = MainMenuLeaderboardController.Install(
                    lobbyCanvas.GetComponent<Canvas>(), button);

                Assert.That(archive, Is.Not.Null);
                button.onClick.Invoke();
                Assert.That(archive.IsOpen, Is.True);
                archive.Close();
                Assert.That(archive.IsOpen, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(lobbyCanvas);
            }
        }

        [Test]
        public void CloseButtonAndEscapeBothDismissOverlay()
        {
            _archive.Open();
            _archive.CloseButton.onClick.Invoke();
            Assert.That(_archive.IsOpen, Is.False);

            _archive.Open();
            _archive.ProcessEscapePressed(true);
            Assert.That(_archive.IsOpen, Is.False);
        }

        [Test]
        public void HeaderShowsCenteredLocalizedLeaderboardTitle()
        {
            var panel = _archive.OverlayRoot.Find("ArchivePanel");
            var heading = panel.Find("ScreenHeading").GetComponent<Text>();
            var accent = panel.Find("HeadingAccent").GetComponent<Image>();

            Assert.That(heading.text, Is.EqualTo("BẢNG XẾP HẠNG"));
            Assert.That(heading.alignment, Is.EqualTo(TextAnchor.MiddleCenter));
            Assert.That((heading.rectTransform.anchorMin.x
                + heading.rectTransform.anchorMax.x) * 0.5f,
                Is.EqualTo(0.5f).Within(0.001f));
            Assert.That(heading.rectTransform.rect.width,
                Is.EqualTo(720f).Within(0.01f));
            var visuals = Resources.Load<LeaderboardArchiveVisuals>("LeaderboardArchive/Visuals");
            Assert.That(visuals, Is.Not.Null);
            Assert.That(heading.font, Is.SameAs(visuals.headingFont));
            Assert.That(heading.font.HasCharacter('Ế'), Is.True, "The heading font must render Vietnamese accents.");
            Assert.That(accent.color.a, Is.GreaterThan(0f));
        }

        [Test]
        public void OpeningArchiveRestoresRenderableLeaderboardHeading()
        {
            var heading = _archive.OverlayRoot.Find("ArchivePanel/ScreenHeading")
                .GetComponent<Text>();
            heading.enabled = false;
            heading.canvasRenderer.SetAlpha(0f);

            _archive.Open();
            Canvas.ForceUpdateCanvases();

            Assert.That(heading.enabled, Is.True);
            Assert.That(heading.canvasRenderer.GetAlpha(), Is.EqualTo(1f).Within(0.001f));
            Assert.That(heading.cachedTextGenerator.characterCount, Is.GreaterThan(0));
        }

        [Test]
        public void HostAndJoinDialogContentShareTheWindowCenterAxis()
        {
            const string scenePath = "Assets/Scenes/MainMenu.unity";
            Scene previous = SceneManager.GetActiveScene();
            string previousPath = previous.path;
            Scene scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);

            try
            {
                var controller = Object.FindAnyObjectByType<MainMenuMatchmakingController>(
                    FindObjectsInactive.Include);
                Assert.That(controller, Is.Not.Null);
                typeof(MainMenuMatchmakingController)
                    .GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(controller, null);

                Transform canvas = scene.GetRootGameObjects()
                    .SelectMany(root => root.GetComponentsInChildren<Canvas>(true))
                    .Single(item => item.name == "MainMenuCanvas").transform;
                RectTransform window = canvas.Find(
                    "MatchmakingDialog/Window") as RectTransform;
                Assert.That(window, Is.Not.Null);
                AssertMatchmakingContentCentered(window);

                typeof(MainMenuMatchmakingController)
                    .GetField("_hostMode", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(controller, true);
                typeof(MainMenuMatchmakingController)
                    .GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(controller, null);
                AssertMatchmakingContentCentered(window);
            }
            finally
            {
                if (!string.IsNullOrEmpty(previousPath) && previousPath != scene.path)
                    EditorSceneManager.OpenScene(previousPath, OpenSceneMode.Single);
            }
        }

        private static void AssertChildCentered(RectTransform parent, string name)
        {
            RectTransform rect = parent.Find(name) as RectTransform;
            Assert.That(rect, Is.Not.Null, name + " is missing.");
            Assert.That(rect.anchoredPosition.x, Is.EqualTo(0f).Within(0.001f),
                name + " center");

            Text label = rect.GetComponent<Text>();
            if (label != null)
                Assert.That(label.alignment, Is.EqualTo(TextAnchor.MiddleCenter));
        }

        private static void AssertMatchmakingContentCentered(RectTransform window)
        {
            AssertChildCentered(window, "TitleText");
            AssertChildCentered(window, "RoomLabel");
            AssertChildCentered(window, "RoomCodeInput");
            AssertChildCentered(window, "DifficultyRow");

            RectTransform confirm = window.Find("ConfirmButton") as RectTransform;
            RectTransform back = window.Find("BackButton") as RectTransform;
            Assert.That(confirm.rect.width, Is.EqualTo(back.rect.width).Within(0.001f));
            float confirmCenter = confirm.anchoredPosition.x
                + confirm.rect.width * (0.5f - confirm.pivot.x);
            float backCenter = back.anchoredPosition.x
                + back.rect.width * (0.5f - back.pivot.x);
            Assert.That((confirmCenter + backCenter) * 0.5f,
                Is.EqualTo(0f).Within(0.001f));
        }

        [Test]
        public void MatchmakingRoomCodePlaceholderIsEmpty()
        {
            var inputObject = new GameObject("RoomCodeInput", typeof(RectTransform),
                typeof(Image), typeof(InputField));
            var placeholderObject = new GameObject("Placeholder", typeof(RectTransform),
                typeof(Text));
            placeholderObject.transform.SetParent(inputObject.transform, false);
            var input = inputObject.GetComponent<InputField>();
            var placeholder = placeholderObject.GetComponent<Text>();
            placeholder.text = "Nhập mã phòng";
            input.placeholder = placeholder;

            try
            {
                typeof(MainMenuMatchmakingController)
                    .GetMethod("ClearRoomCodePlaceholder",
                        BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { input });

                Assert.That(placeholder.text, Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(inputObject);
            }
        }

        [Test]
        public void TabsAndFiltersRemainIndependent()
        {
            _archive.Open();
            Assert.That(_archive.CurrentMode, Is.EqualTo(LeaderboardMode.Solo));
            Assert.That(_archive.SelectedMap, Is.EqualTo("SciFi"));
            Assert.That(_archive.SelectedDifficulty, Is.EqualTo("NORMAL"));

            _archive.OverlayRoot.Find("ArchivePanel/TeamTab")
                .GetComponent<Button>().onClick.Invoke();
            _archive.OverlayRoot.Find("ArchivePanel/MapFilter")
                .GetComponent<Button>().onClick.Invoke();
            _archive.OverlayRoot.Find("ArchivePanel/DifficultyFilter")
                .GetComponent<Button>().onClick.Invoke();

            Assert.That(_archive.CurrentMode, Is.EqualTo(LeaderboardMode.Team));
            Assert.That(_archive.SelectedMap, Is.EqualTo("Scene_A"));
            Assert.That(_archive.SelectedDifficulty, Is.EqualTo("HARD"));
        }

        [Test]
        public void EntriesSortAscendingAndFormatAsMinutesDotSeconds()
        {
            var entries = new[]
            {
                new LeaderboardEntryDto { rank = 3, durationCentiseconds = 32700 },
                new LeaderboardEntryDto { rank = 1, durationCentiseconds = 18100 },
                new LeaderboardEntryDto { rank = 2, durationCentiseconds = 23500 }
            };
            var sorted = LeaderboardPresentation.OrderEntries(entries);

            Assert.That(sorted[0].rank, Is.EqualTo(1));
            Assert.That(sorted[1].rank, Is.EqualTo(2));
            Assert.That(sorted[2].rank, Is.EqualTo(3));
            Assert.That(LeaderboardPresentation.FormatDuration(32700),
                Is.EqualTo("05.27"));
            Assert.That(entries[0].rank, Is.EqualTo(3));
        }

        [Test]
        public void RequestKeepsModeMapDifficultyAndPageSeparate()
        {
            string solo = LeaderboardApiService.BuildEndpoint(
                LeaderboardMode.Solo, "SciFi", "NORMAL", 1, 10);
            string team = LeaderboardApiService.BuildEndpoint(
                LeaderboardMode.Team, "Scene_A", "HARD", 2, 10);

            Assert.That(solo, Does.Contain("mode=SOLO"));
            Assert.That(solo, Does.Contain("mapId=SciFi"));
            Assert.That(solo, Does.Contain("difficulty=NORMAL"));
            Assert.That(team, Does.Contain("mode=TEAM"));
            Assert.That(team, Does.Contain("mapId=Scene_A"));
            Assert.That(team, Does.Contain("difficulty=HARD"));
            Assert.That(team, Does.Contain("page=2"));
        }

        [Test]
        public void ArchiveResourcesContainArtAndBindableRowPrefab()
        {
            var visuals = Resources.Load<LeaderboardArchiveVisuals>(
                "LeaderboardArchive/Visuals");
            Assert.That(visuals, Is.Not.Null);
            Assert.That(visuals.dossierMetal, Is.Not.Null);
            Assert.That(visuals.surveillanceStill, Is.Not.Null);
            Assert.That(visuals.tornNote, Is.Not.Null);
            Assert.That(visuals.agedTape, Is.Not.Null);
            Assert.That(visuals.fingerprint, Is.Not.Null);
            Assert.That(visuals.operatorPortrait, Is.Not.Null);
            Assert.That(visuals.spectralFont, Is.Not.Null);
            Assert.That(visuals.hoverClip, Is.Not.Null);

            var row = Resources.Load<GameObject>(
                "LeaderboardArchive/LeaderboardRow");
            Assert.That(row, Is.Not.Null);
            Assert.That(row.GetComponent<RectTransform>(), Is.Not.Null);
            Assert.That(row.GetComponent<Image>(), Is.Not.Null);
            Assert.That(row.GetComponent<LeaderboardRowView>(), Is.Not.Null);
            AssertChildComponent<Image>(row, "MedalRule");
            AssertChildComponent<Text>(row, "Rank");
            AssertChildComponent<Image>(row, "Avatar");
            AssertChildComponent<Text>(row, "Avatar/AvatarInitials");
            AssertChildComponent<Text>(row, "Name");
            AssertChildComponent<Text>(row, "Duration");
        }

        [Test]
        public void RecordsUseAMaskedVerticalScrollViewport()
        {
            var viewport = _archive.OverlayRoot.Find(
                "ArchivePanel/RecordsViewport");
            Assert.That(viewport, Is.Not.Null);
            Assert.That(viewport.GetComponent<RectMask2D>(), Is.Not.Null);
            var scroll = viewport.GetComponent<ScrollRect>();
            Assert.That(scroll, Is.Not.Null);
            Assert.That(scroll.vertical, Is.True);
            Assert.That(scroll.horizontal, Is.False);
            Assert.That(scroll.viewport, Is.SameAs(viewport));
            Assert.That(scroll.content, Is.SameAs(viewport.Find("Entries")));
        }

        [Test]
        public void EmptyAndConnectionErrorHaveDistinctArchiveStates()
        {
            var viewport = _archive.OverlayRoot.Find(
                "ArchivePanel/RecordsViewport");
            var message = viewport.Find("BodyMessage").GetComponent<Text>();
            var retry = viewport.Find("RetryButton").gameObject;
            var radio = viewport.Find("RadioSignal").gameObject;
            var entries = viewport.Find("Entries").gameObject;

            _archive.PresentState(
                MainMenuLeaderboardController.ArchiveState.Empty);
            Assert.That(message.text, Does.Contain(GameLanguage.Choose(
                "CHƯA CÓ THÀNH TÍCH", "NO EXTRACTIONS")));
            Assert.That(retry.activeSelf, Is.True);
            Assert.That(radio.activeSelf, Is.False);
            Assert.That(entries.activeSelf, Is.False);

            _archive.PresentState(
                MainMenuLeaderboardController.ArchiveState.Error);
            Assert.That(message.text, Does.Contain(GameLanguage.Choose(
                "KHÔNG CÓ KẾT NỐI", "CONNECTION UNAVAILABLE")));
            Assert.That(retry.activeSelf, Is.True);
            Assert.That(radio.activeSelf, Is.True);
            Assert.That(entries.activeSelf, Is.False);

            _archive.PresentState(
                MainMenuLeaderboardController.ArchiveState.Records, 3);
            Assert.That(entries.activeSelf, Is.True);
            Assert.That(retry.activeSelf, Is.False);
        }

        [Test]
        public void LoadingAndConnectionErrorDisablePagination()
        {
            var panel = _archive.OverlayRoot.Find("ArchivePanel");
            var previous = panel.Find("PreviousPage").GetComponent<Button>();
            var next = panel.Find("NextPage").GetComponent<Button>();

            previous.interactable = true;
            next.interactable = true;
            _archive.PresentState(
                MainMenuLeaderboardController.ArchiveState.Loading);
            Assert.That(previous.interactable, Is.False);
            Assert.That(next.interactable, Is.False);

            previous.interactable = true;
            next.interactable = true;
            _archive.PresentState(
                MainMenuLeaderboardController.ArchiveState.Error);
            Assert.That(previous.interactable, Is.False);
            Assert.That(next.interactable, Is.False);
        }

        [Test]
        public void SafeAreaMovesWholeUtilityBarAndRestoresFullScreenPosition()
        {
            var profile = (RectTransform)_profile.transform;
            var trophy = (RectTransform)_archive.TrophyButton.transform;
            var bar = (RectTransform)profile.parent;
            var originalPosition = bar.anchoredPosition;
            var safe = new Rect(90f, 40f, 1650f, 920f);

            _archive.ApplySafeArea(safe, new Vector2(1920f, 1080f));

            Assert.That(bar.anchoredPosition.x,
                Is.LessThan(originalPosition.x));
            Assert.That(bar.anchoredPosition.y,
                Is.LessThan(originalPosition.y));
            Assert.That(trophy.anchoredPosition.y,
                Is.EqualTo(profile.anchoredPosition.y));
            Assert.That(trophy.anchoredPosition.x
                - (profile.anchoredPosition.x + profile.rect.width),
                Is.EqualTo(UtilityBarStyle.Gap).Within(0.01f));
            var panel = (RectTransform)_archive.OverlayRoot.Find("ArchivePanel");
            Assert.That(panel.anchorMin.x,
                Is.EqualTo(safe.center.x / 1920f).Within(0.001f));
            Assert.That(panel.anchorMin.y,
                Is.EqualTo(safe.center.y / 1080f).Within(0.001f));

            _archive.ApplySafeArea(new Rect(0f, 0f, 1920f, 1080f),
                new Vector2(1920f, 1080f));
            Assert.That(bar.anchoredPosition,
                Is.EqualTo(originalPosition));
        }

        [Test]
        public void PanelScaleFitsInsideSmallAvailableArea()
        {
            float scale = MainMenuLeaderboardController.ComputePanelScale(
                900f, 600f);
            Assert.That(scale, Is.GreaterThan(0f).And.LessThan(1f));
            Assert.That(1530f * scale, Is.LessThanOrEqualTo(900.01f));
            Assert.That(860f * scale, Is.LessThanOrEqualTo(600.01f));
            Assert.That(scale, Is.EqualTo(Mathf.Min(900f / 1530f, 600f / 860f)).Within(0.0001f));
        }

        private static void AssertChildComponent<T>(GameObject root, string path)
            where T : Component
        {
            var child = root.transform.Find(path);
            Assert.That(child, Is.Not.Null, path + " is missing from the row prefab");
            Assert.That(child.GetComponent<T>(), Is.Not.Null,
                path + " lacks " + typeof(T).Name);
        }
    }
}
