using System;
using EchoProtocol.Audio;
using EchoProtocol.Networking;
using EchoProtocol.Settings;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;
using UnityEngine.Video;

namespace EchoProtocol.UI.Result
{
    // The footage is rendered from the gameplay landmarks in the Editor. The local
    // Result scene never needs to reload or run any of the gameplay objects to play it.
    internal sealed class ResultEndingPresentation : MonoBehaviour
    {
        private const float MediaTimeout = 5f;
        private const float PurgeRetaliationStart = 5.5f;
        private const float PurgeStrikeTime = 9.48f;
        private const float CargoDepartureShot = 4.08f;
        private CanvasGroup _group;
        private Text _caption;
        private VideoPlayer _video;
        private RawImage _picture;
        private AudioSource _room, _videoAudio;
        private Action _skip;
        private bool _furnaceAudio;
        private bool _purgeRetaliation;
        private bool _floodedCargoDeparture;
        private bool _videoFinished;
        private float _skipHeld;
        private const float SkipFadeSeconds = .20f;
        private float _skipFadeStarted = -1f;
        private float _skipStartGain;
        private float _requestedAt;
        private float _startedAt = -1f;
        private float _duration;

        internal static ResultEndingPresentation Create(
            RectTransform parent, ResultSnapshot result, Font font, Action skip)
        {
            if (result == null || result.IsSalvage || result.SceneName == LobbyMapCatalog.SalvageScene
                || !LobbyMapCatalog.IsGameplayScene(result.SceneName)) return null;
            var root = Rect("Mission Ending", parent, Vector2.zero, Vector2.one);
            var ending = root.gameObject.AddComponent<ResultEndingPresentation>();
            ending.Build(root, result, font, skip);
            return ending;
        }

        private void Build(RectTransform root, ResultSnapshot result, Font font, Action skip)
        {
            _skip = skip;
            _group = gameObject.AddComponent<CanvasGroup>();
            _requestedAt = Time.unscaledTime;
            bool positive = result.Outcome == NetworkMatchResult.Win;
            _furnaceAudio = positive && result.SceneName == AlienHuntMission.SceneName;
            _duration = positive ? 8f : 5f;

            Panel("Matte", root, Vector2.zero, Vector2.one, Color.black);
            var media = Rect("Media Frame", root, Vector2.zero, Vector2.one);
            var aspect = media.gameObject.AddComponent<AspectRatioFitter>();
            aspect.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
            aspect.aspectRatio = 16f / 9f;
            _picture = Rect("Map Cinematic", media, Vector2.zero, Vector2.one).gameObject.AddComponent<RawImage>();
            _picture.enabled = false;
            _picture.raycastTarget = false;
            Panel("Grade", media, Vector2.zero, Vector2.one, new Color(0.015f, 0.015f, 0.02f, positive ? .08f : .43f));

            _caption = Label("Outcome", media, new Vector2(.10f, .108f), new Vector2(.90f, .208f), font,
                EndingCaption(result), 36, Color.white);
            _caption.gameObject.AddComponent<Shadow>().effectDistance = new Vector2(1.5f, -1.5f);
            _caption.canvasRenderer.SetAlpha(0f);
            var hit = Panel("Skip", root, new Vector2(.78f, .024f), new Vector2(.97f, .078f),
                new Color(.09f, .10f, .10f, .98f));
            hit.raycastTarget = true;
            var button = hit.gameObject.AddComponent<Button>();
            button.targetGraphic = hit;
            button.onClick.AddListener(RequestSkip);
            Label("Label", hit.rectTransform, Vector2.zero, Vector2.one, font,
                GameLanguage.Choose("BỎ QUA", "SKIP"), 21, IndustrialUiStyle.Accent);
            IndustrialUiStyle.Button(button, false);
            Label("Keyboard Hint", root, new Vector2(.035f, .024f), new Vector2(.30f, .078f), font,
                GameLanguage.Choose("Giữ SPACE để bỏ qua", "Hold SPACE to skip"), 18, IndustrialUiStyle.Muted);

            _room = GameAudioRuntime.CreateSource(gameObject, false);
            string roomCue = result.SceneName == LobbyMapCatalog.ExplorationScene ? "atmosphere/flooded_water"
                : _furnaceAudio ? "purge_furnace/fire_loop"
                : "map_ambience/facility_room_tone_loop";
            GameAudioRuntime.Loop(_room, roomCue, 0f);
            // The Flooded Grounds footage shows a successful recovery from its first shot.
            if (!positive && result.SceneName == LobbyMapCatalog.ExplorationScene) return;
            var clip = Resources.Load<VideoClip>("Cinematics/Endings/" + result.SceneName);
            if (clip == null) return;
            _floodedCargoDeparture = positive && result.SceneName == LobbyMapCatalog.ExplorationScene
                && clip.audioTrackCount > 0;
            _purgeRetaliation = _furnaceAudio && clip.length > PurgeRetaliationStart;
            if (positive) _duration = (float)clip.length;
            _video = gameObject.AddComponent<VideoPlayer>();
            _video.playOnAwake = false;
            _video.isLooping = false;
            _video.clip = clip;
            _video.audioOutputMode = VideoAudioOutputMode.None;
            if (positive && clip.audioTrackCount > 0)
            {
                _videoAudio = GameAudioRuntime.CreateSource(gameObject, false);
                _videoAudio.volume = 0f;
                _video.audioOutputMode = VideoAudioOutputMode.AudioSource;
                _video.controlledAudioTrackCount = 1;
                _video.EnableAudioTrack(0, true);
                _video.SetTargetAudioSource(0, _videoAudio);
            }
            _video.renderMode = VideoRenderMode.APIOnly;
            _video.waitForFirstFrame = true;
            _video.playbackSpeed = positive ? 1f : .57f;
            _video.prepareCompleted += PlayPrepared;
            _video.errorReceived += OnVideoError;
            _video.loopPointReached += OnVideoFinished;
            _video.Prepare();
        }

        private void PlayPrepared(VideoPlayer video) => video.Play();

        private void OnVideoFinished(VideoPlayer video) => _videoFinished = true;

        private void OnVideoError(VideoPlayer video, string message)
        {
            UseCaptionFallback();
            Debug.LogWarning("[Result] Ending footage unavailable: " + message);
        }

        private void UseCaptionFallback()
        {
            _picture.enabled = false;
            ReleaseVideo();
            _purgeRetaliation = false;
            _floodedCargoDeparture = false;
            _duration = 3f;
            _startedAt = -1f;
        }

        private void RequestSkip()
        {
            if (_skipFadeStarted >= 0f) return;
            if (_videoAudio == null || _video == null || !_video.isPlaying)
            {
                _skip?.Invoke();
                return;
            }
            _skipStartGain = _videoAudio.volume;
            _skipFadeStarted = Time.unscaledTime;
        }

        internal bool Present()
        {
            if (Keyboard.current != null && Keyboard.current.spaceKey.isPressed)
            {
                _skipHeld += Time.unscaledDeltaTime;
                if (_skipHeld >= .65f)
                {
                    if (_videoAudio != null) _videoAudio.volume = 0f;
                    return true;
                }
            }
            else _skipHeld = 0f;

            float now = Time.unscaledTime;
            if (_skipFadeStarted >= 0f)
            {
                float fade = Mathf.Clamp01((now - _skipFadeStarted) / SkipFadeSeconds);
                if (_videoAudio != null) _videoAudio.volume = _skipStartGain * (1f - fade);
                return fade >= 1f || _videoFinished;
            }
            if (_video != null && !_picture.enabled)
            {
                if (_video.frame >= 0 && _video.texture != null)
                {
                    _picture.texture = _video.texture;
                    _picture.enabled = true;
                }
                else if (now - _requestedAt < MediaTimeout) return false;
                else UseCaptionFallback();
            }
            if (_startedAt < 0f) _startedAt = now;
            float footageTime = _video != null ? (float)_video.time : now - _startedAt;
            float elapsed = _video != null ? footageTime / _video.playbackSpeed : footageTime;
            if (_videoFinished || elapsed >= _duration || now - _startedAt >= _duration + MediaTimeout) return true;

            float mediaFade = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(_duration - .50f, _duration, elapsed));
            _group.alpha = Mathf.SmoothStep(0f, 1f, elapsed / .32f) * mediaFade;
            float captionAlpha = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.70f, 1.30f, elapsed));
            if (_purgeRetaliation && footageTime >= PurgeRetaliationStart)
            {
                _caption.text = GameLanguage.Choose(
                    "Đàn non đã mất. Lizard thất bại trong nhiệm vụ bảo vệ.",
                    "The young are gone. Lizard failed to protect them.");
                captionAlpha = 1f - Mathf.InverseLerp(PurgeStrikeTime - .38f, PurgeStrikeTime, footageTime);
            }
            else if (_floodedCargoDeparture && footageTime >= CargoDepartureShot)
            {
                _caption.text = GameLanguage.Choose(
                    "Tàu đang đưa đĩa bay về cơ sở nghiên cứu.",
                    "The boat is taking the saucer back to the research facility.");
            }
            _caption.canvasRenderer.SetAlpha(captionAlpha);
            float voiceGain = EchoProtocol.Voice.VoicePlayerBinding.AnyRemoteSpeaking ? .55f : 1f;
            if (_videoAudio != null)
            {
                _room.volume = 0f;
                float skipGain = 1f - Mathf.InverseLerp(.65f - SkipFadeSeconds, .65f, _skipHeld);
                _videoAudio.volume = .93f * voiceGain * skipGain * _group.alpha;
            }
            else _room.volume = .13f * voiceGain * _group.alpha;
            return false;
        }

        internal void Stop()
        {
            gameObject.SetActive(false);
            Destroy(gameObject);
        }

        private void OnDisable()
        {
            if (_room != null) _room.Stop();
            ReleaseVideo();
        }

        private void ReleaseVideo()
        {
            if (_video == null) return;
            _video.prepareCompleted -= PlayPrepared;
            _video.errorReceived -= OnVideoError;
            _video.loopPointReached -= OnVideoFinished;
            _video.Stop();
            if (_videoAudio != null) _videoAudio.Stop();
            _videoAudio = null;
            if (_picture != null) _picture.texture = null;
            _video = null;
        }

        internal static string EndingCaption(ResultSnapshot result)
        {
            if (result.IsSalvage)
            {
                if (result.SalvageStoppedByCrew) return GameLanguage.Choose(
                    "Đội đã kết thúc chuyến thu hồi.", "The team concluded the salvage run.");
                return result.SalvageCrewWiped ? GameLanguage.Choose(
                    "Đội thu hồi không thể tiếp tục.", "The salvage team could not continue.") : GameLanguage.Choose(
                    $"Chưa đạt mục tiêu ngày {result.SalvageLevel}.", $"Day {result.SalvageLevel} target was not met.");
            }
            if (result.Outcome != NetworkMatchResult.Win)
                return result.EndReason switch
                {
                    NetworkMatchEndReason.AllPlayersEliminated => GameLanguage.Choose(
                        "Không còn ai có thể tiếp tục.", "No team members remain operational."),
                    NetworkMatchEndReason.MatchTimeout => GameLanguage.Choose(
                        "Đã hết thời gian nhiệm vụ.", "Mission time expired."),
                    NetworkMatchEndReason.EscapeTimeout => GameLanguage.Choose(
                        "Đã hết thời gian sơ tán.", "The evacuation window has closed."),
                    _ => GameLanguage.Choose("Nhiệm vụ thất bại.", "Mission failed.")
                };
            if (result.SceneName == AlienHuntMission.SceneName)
                return GameLanguage.Choose("Hoàn tất mục tiêu Thanh Trừng.", "Purge objective complete.");
            if (result.HasCompleteEvacuationRoster && result.ConfirmedEvacuees > 0)
            {
                if (result.TeamSize == 1) return GameLanguage.Choose("Đã sơ tán.", "Evacuated.");
                if (result.ConfirmedEvacuees == 1) return GameLanguage.Choose(
                    "Chỉ một người đã sơ tán.", "Only one team member evacuated.");
                return GameLanguage.Choose($"Đã sơ tán {result.ConfirmedEvacuees}/{result.TeamSize} người.",
                    $"{result.ConfirmedEvacuees}/{result.TeamSize} team members evacuated.");
            }
            return result.SceneName == LobbyMapCatalog.ExplorationScene
                ? GameLanguage.Choose("Đã xác nhận lên tàu.", "Boarding confirmed.")
                : GameLanguage.Choose("Đã xác nhận sơ tán.", "Evacuation confirmed.");
        }

        private static RectTransform Rect(string name, Transform parent, Vector2 min, Vector2 max)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(parent, false);
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            return rect;
        }

        private static Image Panel(string name, Transform parent, Vector2 min, Vector2 max, Color color)
        {
            var panel = Rect(name, parent, min, max).gameObject.AddComponent<Image>();
            panel.color = color;
            panel.raycastTarget = false;
            return panel;
        }

        private static Text Label(string name, Transform parent, Vector2 min, Vector2 max,
            Font font, string value, int size, Color color)
        {
            var label = Rect(name, parent, min, max).gameObject.AddComponent<Text>();
            label.font = font != null ? font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = size;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 14;
            label.resizeTextMaxSize = size;
            label.alignment = TextAnchor.MiddleCenter;
            label.color = color;
            label.text = value;
            label.raycastTarget = false;
            return label;
        }
    }
}
