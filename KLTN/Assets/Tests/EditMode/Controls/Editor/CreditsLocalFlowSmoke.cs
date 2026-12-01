using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using EchoProtocol.Audio;
using EchoProtocol.Core;
using EchoProtocol.UI.Credits;
using EchoProtocol.UI.Result;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace EchoProtocol.Tests.EditMode.Controls
{
    // Invoked by the PlayMode asmdef through reflection, as it cannot reference Assembly-CSharp.
    public sealed class CreditsLocalFlowSmoke
    {
        private Scene _result, _lobby;
        private float _previousTimeScale = 1;

        public IEnumerator FrontEndMusicContinuesAndCrossfadesWithCredits()
        {
            var original = SceneManager.GetActiveScene();
            var login = SceneManager.CreateScene(GameConstants.SceneLogin);
            var menu = SceneManager.CreateScene(GameConstants.SceneMainMenu);
            var lobby = SceneManager.CreateScene("Audio test lobby");
            var listener = new GameObject("Audio test listener", typeof(AudioListener));
            SceneManager.MoveGameObjectToScene(listener, login);
            float savedMusic = GameAudioSettings.MusicVolume;
            try
            {
                SceneManager.SetActiveScene(login);
                yield return new WaitForSecondsRealtime(1.1f);
                var runtime = Object.FindAnyObjectByType<GameAudioRuntime>();
                var music = Array.Find(runtime.GetComponents<AudioSource>(), audio => audio.clip != null && audio.clip.name == "FrontEnd");
                Assert.That(music, Is.Not.Null);
                Assert.That(music.isPlaying, Is.True);
                Assert.That(music.outputAudioMixerGroup.name, Is.EqualTo("Music"));
                int loginSample = music.timeSamples;
                SceneManager.SetActiveScene(menu);
                yield return new WaitForSecondsRealtime(.25f);
                Assert.That(music.timeSamples, Is.GreaterThan(loginSample));
                Assert.That(music.volume, Is.GreaterThan(.65f));

                var preview = CreditsFlow.PlayPreviewAsync();
                float deadline = Time.realtimeSinceStartup + 10f;
                while (CreditsController.Active == null && Time.realtimeSinceStartup < deadline) yield return null;
                var credits = CreditsController.Active;
                Assert.That(credits, Is.Not.Null);
                yield return new WaitForSecondsRealtime(1.35f);
                var track = credits.GetComponentInChildren<AudioSource>();
                Assert.That(track.clip.name, Is.EqualTo("Credits"));
                Assert.That(track.outputAudioMixerGroup, Is.SameAs(music.outputAudioMixerGroup));
                Assert.That(track.isPlaying, Is.True);
                Assert.That(track.volume, Is.GreaterThan(.7f));
                Assert.That(music.volume, Is.Zero);
                Assert.That(music.mute, Is.False);
                GameAudioSettings.SetMusicVolume(0f);
                Assert.That(track.outputAudioMixerGroup.audioMixer.GetFloat("MusicVolume", out var muted) && muted <= -79f);
                GameAudioSettings.SetMusicVolume(savedMusic);

                var playback = (CreditsRollPlayback)typeof(CreditsController)
                    .GetField("_playback", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(credits);
                playback.Tick(1f, true, 100f, 1.2f, 100f, 6f, 1f);
                yield return new WaitForSecondsRealtime(.40f);
                Assert.That(track.volume, Is.InRange(.15f, .75f));
                deadline = Time.realtimeSinceStartup + 5f;
                while (!preview.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(preview.IsCompletedSuccessfully, Is.True);
                yield return new WaitForSecondsRealtime(.84f);
                Assert.That(music.volume, Is.GreaterThan(.7f));

                SceneManager.SetActiveScene(lobby);
                yield return new WaitForSecondsRealtime(.21f);
                Assert.That(music.volume, Is.InRange(.1f, .72f));
                yield return new WaitForSecondsRealtime(.70f);
                Assert.That(music.isPlaying, Is.False);
            }
            finally
            {
                GameAudioSettings.SetMusicVolume(savedMusic);
                SceneManager.SetActiveScene(original);
                SceneManager.UnloadSceneAsync(lobby);
                SceneManager.UnloadSceneAsync(menu);
                SceneManager.UnloadSceneAsync(login);
            }
        }

        public IEnumerator MissionEndingDecodesAndRevealsExistingReport()
        {
            foreach (string map in new[] { "SciFi", "Scene_A", "Scene_B", "Salvage_SciFi" })
            {
                bool salvage = map == "Salvage_SciFi";
                var snapshot = new ResultSnapshot(
                    salvage ? EchoProtocol.Networking.NetworkMatchResult.Lose : EchoProtocol.Networking.NetworkMatchResult.Win,
                    EchoProtocol.Networking.NetworkMatchEndReason.ObjectiveCompleted, 120, 1, 1, 1, "", true,
                    Array.Empty<ResultPlayerSnapshot>(), salvageLevel: salvage ? 2 : 0,
                    sceneName: map, confirmedEvacuees: 1, hasCompleteEvacuationRoster: true);
                typeof(ResultSession).GetProperty("Current").SetValue(null, snapshot);
                yield return SceneManager.LoadSceneAsync(GameConstants.SceneResult, LoadSceneMode.Additive);
                _result = SceneManager.GetSceneByName(GameConstants.SceneResult);
                SceneManager.SetActiveScene(_result);
                yield return null;
                var result = Object.FindAnyObjectByType<CinematicResultSceneController>();
                var overlay = result.transform.Find("Mission Ending");
                var report = result.transform.Find("DesignRoot/StatsGroup").GetComponent<CanvasGroup>();
                if (salvage)
                {
                    Assert.That(overlay, Is.Null, "Salvage should go directly to the report.");
                    Assert.That(report.alpha, Is.EqualTo(1f));
                    Assert.That(ResultSession.Current, Is.SameAs(snapshot));
                    yield return SceneManager.UnloadSceneAsync(_result);
                    continue;
                }
                Assert.That(overlay, Is.Not.Null, map);
                var media = overlay.Find("Media Frame");
                var footage = media.Find("Map Cinematic").GetComponent<UnityEngine.UI.RawImage>();
                Assert.That(media.GetComponent<UnityEngine.UI.AspectRatioFitter>().aspectMode,
                    Is.EqualTo(UnityEngine.UI.AspectRatioFitter.AspectMode.FitInParent));
                Assert.That(report.alpha, Is.Zero, map);
                if (Application.platform == RuntimePlatform.LinuxEditor)
                {
                    // The Linux runner can fail to import the clip altogether. If it
                    // can import it, exercise the playback error path explicitly.
                    var player = overlay.GetComponent<UnityEngine.Video.VideoPlayer>();
                    if (player != null)
                    {
                        var ending = overlay.GetComponent("ResultEndingPresentation");
                        ending.GetType().GetMethod("OnVideoError", BindingFlags.Instance | BindingFlags.NonPublic)
                            .Invoke(ending, new object[] { player, "Simulated decoder failure" });
                    }
                    Assert.That(footage.enabled, Is.False, map);
                    float fallbackDeadline = Time.realtimeSinceStartup + 12f;
                    while (overlay != null && Time.realtimeSinceStartup < fallbackDeadline) yield return null;
                    Assert.That(overlay == null, Is.True, $"Media fallback did not exit for {map}.");
                    Assert.That(report.alpha, Is.EqualTo(1f));
                    Assert.That(ResultSession.Current, Is.SameAs(snapshot));
                    yield return SceneManager.UnloadSceneAsync(_result);
                    continue;
                }
                float deadline = Time.realtimeSinceStartup + 6f;
                while (overlay != null && !footage.enabled && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(overlay != null && footage.enabled && footage.texture != null, Is.True, $"Video did not decode for {map}.");
                if (map is "Scene_A" or "Scene_B")
                {
                    bool purge = map == "Scene_B";
                    var player = overlay.GetComponent<UnityEngine.Video.VideoPlayer>();
                    Assert.That(player.clip.length, Is.EqualTo(purge ? 17.5d : 10.5d).Within(.05d));
                    Assert.That(player.clip.audioTrackCount, Is.EqualTo(1));
                    Assert.That(player.audioOutputMode, Is.EqualTo(UnityEngine.Video.VideoAudioOutputMode.AudioSource));
                    double cueAt = purge ? 9.5d : 4.15d;
                    deadline = Time.realtimeSinceStartup + 10f;
                    while (overlay != null && player.time < cueAt && Time.realtimeSinceStartup < deadline) yield return null;
                    Assert.That(overlay != null && player.time >= cueAt, Is.True, $"The second shot should play for {map}.");
                    var caption = media.Find("Outcome").GetComponent<UnityEngine.UI.Text>().text;
                    if (purge)
                    {
                        Assert.That(caption, Does.Contain("Lizard"));
                        deadline = Time.realtimeSinceStartup + 6f;
                        while (overlay != null && player.time < 14.3d && Time.realtimeSinceStartup < deadline) yield return null;
                        Assert.That(overlay != null && player.time >= 14.3d, Is.True,
                            "The overhead shot should play before the report.");
                        Assert.That(report.alpha, Is.Zero);
                    }
                    else Assert.That(caption, Does.Contain("đĩa bay").Or.Contain("saucer"));
                }
                if (map == "Scene_A")
                {
                    var player = overlay.GetComponent<UnityEngine.Video.VideoPlayer>();
                    var mediaClock = player.time;
                    player.Pause();
                    yield return new WaitForSecondsRealtime(1.5f);
                    Assert.That(player.time, Is.EqualTo(mediaClock).Within(.15d));
                    Assert.That(report.alpha, Is.Zero);
                    player.Play();
                    var resumed = Time.realtimeSinceStartup;
                    var remaining = player.clip.length - mediaClock;
                    deadline = resumed + (float)remaining + 3f;
                    while (overlay != null && Time.realtimeSinceStartup < deadline) yield return null;
                    Assert.That(Time.realtimeSinceStartup - resumed, Is.GreaterThan(remaining - .35d),
                        "A decoder stall must not consume the remainder of the ending.");
                }
                else
                {
                    overlay.Find("Skip").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
                    deadline = Time.realtimeSinceStartup + 6f;
                    while (overlay != null && Time.realtimeSinceStartup < deadline) yield return null;
                }
                Assert.That(overlay == null, Is.True, map);
                Assert.That(report.alpha, Is.EqualTo(1f), map);
                Assert.That(ResultSession.Current, Is.SameAs(snapshot));
                yield return SceneManager.UnloadSceneAsync(_result);
            }

            var defeat = new ResultSnapshot(EchoProtocol.Networking.NetworkMatchResult.Lose,
                EchoProtocol.Networking.NetworkMatchEndReason.EscapeTimeout, 120, .75f, 0, 2, "", true,
                Array.Empty<ResultPlayerSnapshot>(), sceneName: "Scene_A");
            typeof(ResultSession).GetProperty("Current").SetValue(null, defeat);
            yield return SceneManager.LoadSceneAsync(GameConstants.SceneResult, LoadSceneMode.Additive);
            _result = SceneManager.GetSceneByName(GameConstants.SceneResult);
            SceneManager.SetActiveScene(_result);
            yield return null;
            var defeatResult = Object.FindAnyObjectByType<CinematicResultSceneController>();
            var defeatEnding = defeatResult.transform.Find("Mission Ending");
            Assert.That(defeatEnding, Is.Not.Null);
            Assert.That(defeatEnding.GetComponent<UnityEngine.Video.VideoPlayer>(), Is.Null,
                "A failed recovery must not show the successfully loaded saucer.");
            defeatEnding.Find("Skip").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            Assert.That(defeatResult.transform.Find("DesignRoot/StatsGroup").GetComponent<CanvasGroup>().alpha,
                Is.EqualTo(1f));
        }

        public IEnumerator PreviewKeepsCursorFreeAndRestoresSettingsCursor()
        {
            var settings = new GameObject("Settings cursor owner");
            var modal = new PlayerInteractionControlLock();
            modal.Acquire(settings);
            try
            {
                var preview = CreditsFlow.PlayPreviewAsync();
                float deadline = Time.realtimeSinceStartup + 20;
                while (CreditsController.Active == null && Time.realtimeSinceStartup < deadline) yield return null;
                var credits = CreditsController.Active;
                Assert.That(credits, Is.Not.Null);
                yield return null;
                Assert.That(Cursor.lockState, Is.EqualTo(CursorLockMode.None));
                Assert.That(Cursor.visible, Is.False);
                var texture = (Texture2D)typeof(CreditsController)
                    .GetField("_hiddenCursor", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(credits);
                Assert.That(texture, Is.Not.Null);
                Assert.That(Array.TrueForAll(texture.GetPixels32(), pixel => pixel.a == 0), Is.True);

                Cursor.visible = true;
                yield return null;
                Assert.That(Cursor.visible, Is.False);
                Assert.That(Cursor.lockState, Is.EqualTo(CursorLockMode.None));

                Set(credits, "_playbackRate", 100f);
                deadline = Time.realtimeSinceStartup + 15;
                while (!preview.IsCompleted && Time.realtimeSinceStartup < deadline) yield return null;
                Assert.That(preview.IsCompletedSuccessfully, Is.True);
                Assert.That(modal.IsLocked, Is.True);
                Assert.That(Cursor.visible, Is.True);
                Assert.That(Cursor.lockState, Is.EqualTo(CursorLockMode.None));
            }
            finally
            {
                modal.Release();
                Object.Destroy(settings);
            }
        }

        public IEnumerator ResultCreditsLobby()
        {
            int runnersBefore = Object.FindObjectsByType<Fusion.NetworkRunner>(FindObjectsInactive.Include).Length;
            yield return LoadResultWithReward(true);
            var result = Object.FindAnyObjectByType<CinematicResultSceneController>();
            Assert.That(result.CanShowCredits, Is.True);
            yield return new WaitForSecondsRealtime(9f);
            Assert.That(CreditsController.Active, Is.Null, "Credits must wait for a click.");
            ViewCredits(result);
            float deadline = Time.realtimeSinceStartup + 20;
            while (CreditsController.Active == null && Time.realtimeSinceStartup < deadline) yield return null;
            var credits = CreditsController.Active;
            Assert.That(credits, Is.Not.Null, "Result must load the real AfterCredit scene.");
            var playback = (CreditsRollPlayback)typeof(CreditsController)
                .GetField("_playback", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(credits);
            playback.Tick(3f, true, 4f, .25f, 90f, 4f, 2f);
            deadline = Time.realtimeSinceStartup + 15f;
            while (CreditsFlow.IsResultPlayback && Time.realtimeSinceStartup < deadline) yield return null;
            Assert.That(CreditsFlow.IsResultPlayback, Is.False);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(_result), "Skipping local credits must reveal the result again.");
            Assert.That(ResultSession.Current, Is.Not.Null);
            var mainMenu = result.GetComponentsInChildren<Button>(true).Single(item => item.name == "RetryButton");
            Assert.That(mainMenu.interactable, Is.True);
            Assert.That(mainMenu.GetComponentInChildren<Text>().text,
                Is.EqualTo(EchoProtocol.Settings.GameLanguage.Choose("VỀ MENU CHÍNH", "MAIN MENU")));

            ViewCredits(result);
            deadline = Time.realtimeSinceStartup + 20f;
            while (CreditsController.Active == null && Time.realtimeSinceStartup < deadline) yield return null;
            credits = CreditsController.Active;
            Assert.That(credits, Is.Not.Null);
            yield return null; yield return null;
            Assert.That(credits.HasReferences, Is.True);
            Assert.That(credits.gameObject.scene.name, Is.EqualTo("DontDestroyOnLoad"));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(_result), "Local credits must not take over Fusion's active scene.");
            var completion = credits.Completion;
            Set(credits, "_playbackRate", 30f);
            _previousTimeScale = Time.timeScale;
            Time.timeScale = 0;
            var music = credits.GetComponentInChildren<AudioSource>();
            Assert.That(music.isPlaying, Is.True); Assert.That(music.spatialBlend, Is.Zero);
            Assert.That(music.outputAudioMixerGroup?.name, Is.EqualTo("Music"));
            float y = credits.Content.anchoredPosition.y;
            deadline = Time.realtimeSinceStartup + 4f;
            while (credits.Content.anchoredPosition.y <= y && Time.realtimeSinceStartup < deadline)
                yield return null;
            Assert.That(credits.Content.anchoredPosition.y, Is.GreaterThan(y));
            // Simulate the host's shared scene handoff with a local Lobby fixture. The viewer must survive.
            _lobby = SceneManager.CreateScene(GameConstants.SceneLobby);
            SceneManager.SetActiveScene(_lobby);
            yield return SceneManager.UnloadSceneAsync(_result);
            Assert.That(credits != null && !completion.IsCompleted, Is.True);
            Assert.That(ResultSession.Current, Is.Not.Null, "Credits completion must precede Lobby result cleanup.");
            deadline = Time.realtimeSinceStartup + 15;
            while (CreditsFlow.IsResultPlayback && Time.realtimeSinceStartup < deadline) yield return null;
            yield return null;
            Assert.That(completion.IsCompletedSuccessfully, Is.True);
            Assert.That(CreditsFlow.IsResultPlayback, Is.False);
            Assert.That(CreditsController.Active, Is.Null);
            Assert.That(ResultSession.Current, Is.Null);
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(_lobby));
            Assert.That(SceneManager.GetSceneByName(GameConstants.SceneCredits).isLoaded, Is.False);
            Assert.That(Object.FindObjectsByType<Fusion.NetworkRunner>(FindObjectsInactive.Include).Length, Is.EqualTo(runnersBefore));
            Assert.That(PlayerInteractionControlLock.HasModal, Is.False);
        }

        public IEnumerator UnconfirmedRewardReturnsToLobbyWithoutLoadingCredits()
        {
            yield return LoadResultWithReward(false);
            var result = Object.FindAnyObjectByType<CinematicResultSceneController>();
            Assert.That(result.CanShowCredits, Is.False);
            MoveToLobbyFixture();
            ReturnToLobby(result);
            yield return null;
            Assert.That(CreditsFlow.IsResultPlayback, Is.False);
            Assert.That(CreditsController.Active, Is.Null);
            Assert.That(ResultSession.Current, Is.Null);
        }

        public IEnumerator MissingCreditsContentKeepsResultOpen()
        {
            yield return LoadResultWithReward(true);
            var result = Object.FindAnyObjectByType<CinematicResultSceneController>();
            var data = Resources.Load<CreditsData>("UI/Credits/EchoCreditsData");
            Assert.That(data, Is.Not.Null);
            var sections = data.sections;
            try
            {
                data.sections = Array.Empty<CreditsData.Section>();
                ViewCredits(result);
                yield return null;
                float deadline = Time.realtimeSinceStartup + 20;
                while (CreditsFlow.IsResultPlayback && Time.realtimeSinceStartup < deadline)
                    yield return null;
                yield return null;
                Assert.That(ResultSession.Current, Is.Not.Null);
                Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(_result));
                Assert.That(CreditsFlow.IsResultPlayback, Is.False);
                Assert.That(SceneManager.GetSceneByName(GameConstants.SceneCredits).isLoaded, Is.False);
                Assert.That(CreditsController.Active, Is.Null);
            }
            finally { data.sections = sections; }
        }

        private IEnumerator LoadResultWithReward(bool confirmed)
        {
            yield return SceneManager.LoadSceneAsync(GameConstants.SceneResult, LoadSceneMode.Additive);
            _result = SceneManager.GetSceneByName(GameConstants.SceneResult);
            SceneManager.SetActiveScene(_result);
            yield return null;
            var result = Object.FindAnyObjectByType<CinematicResultSceneController>();
            Assert.That(result, Is.Not.Null);
            // Stub the verified reward boundary, with no authentication or reward submission.
            var snapshot = new ResultSnapshot(EchoProtocol.Networking.NetworkMatchResult.Win,
                EchoProtocol.Networking.NetworkMatchEndReason.PlayerEscaped, 120, 1, 1, 1, "", true,
                Array.Empty<ResultPlayerSnapshot>());
            typeof(ResultSession).GetProperty("Current").SetValue(null, snapshot);
            Set(result, "_snapshot", snapshot);
            Set(result, "_rewardConfirmed", confirmed);
            result.FinishIntro();
        }

        private void MoveToLobbyFixture()
        {
            _lobby = SceneManager.CreateScene(GameConstants.SceneLobby);
            SceneManager.SetActiveScene(_lobby);
        }

        private static void ReturnToLobby(CinematicResultSceneController result) =>
            typeof(CinematicResultSceneController).GetMethod("ReturnToLobby", BindingFlags.NonPublic | BindingFlags.Instance)
                .Invoke(result, null);

        private static void ViewCredits(CinematicResultSceneController result)
        {
            var button = result.GetComponentsInChildren<Button>(true).Single(item => item.name == "CreditsButton");
            Assert.That(button.isActiveAndEnabled && button.interactable, Is.True);
            button.onClick.Invoke();
        }

        public IEnumerator DirectPreviewPlaysFullTimelineWithoutNetworkOrAuthentication()
        {
            var previousScene = SceneManager.GetActiveScene();
            var runnersBefore = Object.FindObjectsByType<Fusion.NetworkRunner>(FindObjectsInactive.Include).Length;
            yield return SceneManager.LoadSceneAsync(GameConstants.SceneCredits, LoadSceneMode.Additive);
            var credits = CreditsController.Active;
            Assert.That(credits, Is.Not.Null);
            var creditsScene = credits.gameObject.scene;
            Assert.That(creditsScene.name, Is.EqualTo(GameConstants.SceneCredits));
            Assert.That(CreditsFlow.IsResultPlayback, Is.False);
            yield return null;
            float started = Time.realtimeSinceStartup;
            float duration = credits.PlannedDuration;
            Assert.That(duration, Is.EqualTo(185.7f).Within(0.01f));
            var platform = (RectTransform)credits.Content.Find("Powered By");
            var teamPhoto = (RectTransform)credits.Content.Find("Team Photo");
            float settled = 0, previousY = float.PositiveInfinity;
            float photoSettled = 0, previousPhotoY = float.PositiveInfinity;
            float playbackSeconds = 0;
            while (!credits.Completion.IsCompleted && Time.realtimeSinceStartup - started < duration + 10)
            {
                playbackSeconds += Time.unscaledDeltaTime;
                float position = credits.Viewport.InverseTransformPoint(platform.TransformPoint(platform.rect.center)).y;
                if (Mathf.Abs(position - credits.Viewport.rect.center.y) < 0.05f && Mathf.Abs(position - previousY) < 0.001f)
                    settled += Time.unscaledDeltaTime;
                previousY = position;
                float photoY = credits.Viewport.InverseTransformPoint(teamPhoto.TransformPoint(teamPhoto.rect.center)).y;
                if (Mathf.Abs(photoY - credits.Viewport.rect.center.y) < 0.05f && Mathf.Abs(photoY - previousPhotoY) < 0.001f)
                    photoSettled += Time.unscaledDeltaTime;
                previousPhotoY = photoY;
                yield return null;
            }
            float actual = Time.realtimeSinceStartup - started;
            Assert.That(credits.Completion.IsCompletedSuccessfully, Is.True);
            // The credits advance with Unity's frame deltas. Editor stalls are covered by the wall-time deadline.
            Assert.That(playbackSeconds, Is.EqualTo(duration).Within(1f));
            Assert.That(settled, Is.EqualTo(3).Within(0.2f));
            Assert.That(photoSettled, Is.EqualTo(5f).Within(0.2f));
            Assert.That(SceneManager.GetActiveScene(), Is.EqualTo(previousScene));
            Assert.That(credits.GetComponentInChildren<AudioSource>().isPlaying, Is.False);
            Assert.That(Object.FindObjectsByType<Fusion.NetworkRunner>(FindObjectsInactive.Include).Length, Is.EqualTo(runnersBefore));
            File.WriteAllText("Temp/Credits.runtime-timing.txt",
                FormattableString.Invariant($"Playback: {playbackSeconds:F2}s, wall time: {actual:F2}s, Powered By centered: {settled:F2}s, team photo centered: {photoSettled:F2}s."));
            yield return SceneManager.UnloadSceneAsync(creditsScene);
        }

        public IEnumerator Cleanup()
        {
            Time.timeScale = _previousTimeScale;
            if (CreditsController.Active != null) Object.Destroy(CreditsController.Active.gameObject);
            yield return null;
            ResultSession.Clear();
            var creditsScene = SceneManager.GetSceneByName(GameConstants.SceneCredits);
            if (creditsScene.IsValid() && creditsScene.isLoaded) yield return SceneManager.UnloadSceneAsync(creditsScene);
            if (_result.IsValid() && _result.isLoaded) yield return SceneManager.UnloadSceneAsync(_result);
            if (_lobby.IsValid() && _lobby.isLoaded) yield return SceneManager.UnloadSceneAsync(_lobby);
        }

        private static void Set(object target, string name, object value) =>
            target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).SetValue(target, value);
    }
}
