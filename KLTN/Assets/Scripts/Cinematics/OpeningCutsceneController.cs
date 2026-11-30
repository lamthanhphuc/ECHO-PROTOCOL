using System.Collections.Generic;
using EchoProtocol.AI.Stalker.Presentation;
using EchoProtocol.Audio;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Loading;
using EchoProtocol.Salvage;
using EchoProtocol.Settings;
using EchoProtocol.UI.HUD;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Fusion;

namespace EchoProtocol.Cinematics
{
    [DefaultExecutionOrder(10000), DisallowMultipleComponent]
    public sealed class OpeningCutsceneController : MonoBehaviour
    {
        [SerializeField] private OpeningCutsceneDefinition _definition;
        [SerializeField] private PlayableDirector _director;
        [SerializeField] private Camera _camera;
        [SerializeField] private AudioListener _listener;
        [SerializeField] private AudioSource _audio;
        [SerializeField] private Light _fillLight;
        [SerializeField] private OpeningCutscenePresentation _presentation;
        [SerializeField] private GameObject[] _shotVisuals;
        private readonly PlayerInteractionControlLock _inputLock = new PlayerInteractionControlLock();
        private readonly Dictionary<Camera, bool> _cameras = new Dictionary<Camera, bool>();
        private readonly Dictionary<AudioListener, bool> _listeners = new Dictionary<AudioListener, bool>();
        private readonly Dictionary<Canvas, bool> _hud = new Dictionary<Canvas, bool>();
        private readonly Dictionary<PlayerFirstPersonVisibility, bool> _bodyViews = new Dictionary<PlayerFirstPersonVisibility, bool>();
        private readonly Dictionary<Renderer, bool> _hiddenRenderers = new Dictionary<Renderer, bool>();
        private readonly Dictionary<Canvas, bool> _hiddenPlayerCanvases = new Dictionary<Canvas, bool>();
        private readonly Dictionary<Light, bool> _hiddenPlayerLights = new Dictionary<Light, bool>();
        private NetworkMatchState _match;
        private SalvageRunState _salvage;
        private Camera _playerCamera;
        private bool _captured, _playing, _voted, _reportedFailure;
        private float _hold, _revealStarted = -1f;
        private int _lastShot = -1;
        private GameAudioCatalog _catalog;
        private AudioSource _ambience;
        private float _releaseAudioVolume;
        private float _fillIntensity;
        private float _gameplayFogDensity;
        private bool _cinematicFogApplied;
        internal static OpeningCutsceneController AudioOwner { get; private set; }

        public OpeningCutsceneDefinition Definition => _definition;
        public PlayableDirector Director => _director;
        public Camera CinematicCamera => _camera;
        public Light FillLight => _fillLight;
        public void SetFillLight(Light light) => _fillLight = light;
        public bool IsPlayable => _definition != null && _definition.IsPlayable && _director != null
            && _director.playableAsset == _definition.timeline && _camera != null && _listener != null
            && _presentation != null && _presentation.IsReady && HasTimelineBindings();

        private bool HasTimelineBindings()
        {
            bool hasOutput = false;
            foreach (var output in _definition.timeline.outputs)
            {
                hasOutput = true;
                if (_director.GetGenericBinding(output.sourceObject) == null) return false;
            }
            return hasOutput;
        }

        public static OpeningCutsceneController FindForScene(Scene scene)
        {
            string name = LobbyMapCatalog.IsGameplayScene(scene.name) ? scene.name : SceneManager.GetActiveScene().name;
            foreach (var controller in FindObjectsByType<OpeningCutsceneController>(FindObjectsInactive.Exclude))
                if (controller._definition != null && controller._definition.sceneName == name) return controller;
            return null;
        }

        public void Configure(OpeningCutsceneDefinition definition, PlayableDirector director, Camera camera,
            AudioListener listener, AudioSource audio, OpeningCutscenePresentation presentation)
        {
            _definition = definition; _director = director; _camera = camera;
            _listener = listener; _audio = audio; _presentation = presentation;
        }

        private void Awake()
        {
            if (_camera != null) _camera.enabled = false;
            if (_listener != null) _listener.enabled = false;
            if (_fillLight != null) _fillLight.enabled = false;
            if (_fillLight != null) _fillIntensity = _fillLight.intensity;
            if (_director != null) _director.playOnAwake = false;
            if (_presentation != null) _presentation.SkipRequested += Vote;
            SetShotVisuals(-1);
            _catalog = Resources.Load<GameAudioCatalog>("GameAudioCatalog");
            GameAudioSettings.RouteEffects(_audio);
        }

        private void OnEnable()
        {
            if (_definition == null || (_definition.sceneName != FloodedMapMission.SceneName
                && _definition.sceneName != AlienHuntMission.SceneName)) return;
            RenderPipelineManager.beginCameraRendering += BeginOpeningCameraRendering;
            RenderPipelineManager.endCameraRendering += EndOpeningCameraRendering;
        }

        private void BeginOpeningCameraRendering(ScriptableRenderContext _, Camera camera)
        {
            if (camera != _camera || !RenderSettings.fog || RenderSettings.fogMode != FogMode.ExponentialSquared
                || _cinematicFogApplied) return;
            // The player's darkness controller writes dense fog each frame, even with its camera disabled.
            // Keep that setting for gameplay and reduce it only while the outdoor Opening camera renders.
            _gameplayFogDensity = RenderSettings.fogDensity;
            RenderSettings.fogDensity = Mathf.Min(_gameplayFogDensity, .008f);
            _cinematicFogApplied = true;
        }

        private void EndOpeningCameraRendering(ScriptableRenderContext _, Camera camera)
        {
            if (camera == _camera) RestoreOpeningFog();
        }

        private void RestoreOpeningFog()
        {
            if (!_cinematicFogApplied) return;
            RenderSettings.fogDensity = _gameplayFogDensity;
            _cinematicFogApplied = false;
        }

        private void LateUpdate()
        {
            if (_definition != null && _definition.sceneName == LobbyMapCatalog.SalvageScene)
            {
                UpdateSalvageOpening();
                return;
            }
            var match = NetworkMatchState.Instance;
            if (match != _match)
            {
                Cleanup(); _match = match; _voted = _reportedFailure = false;
            }
            if (match == null || match.Object == null || !match.Object.IsValid || match.IsEnded
                || NetworkBootstrap.IsHostMigrationReconciliationPending)
            {
                Cleanup(); return;
            }
            if (!match.HasOpeningCutscene) return;
            if (match.IsGameplayReleased)
            {
                RevealGameplay();
                return;
            }
            if (!IsPlayable)
            {
                if (!_reportedFailure && match.OpeningState == OpeningCutsceneState.Playing)
                { _reportedFailure = true; match.ReportOpeningUnavailable(); }
                return;
            }
            bool started = match.OpeningState == OpeningCutsceneState.Playing && match.Runner.Tick.Raw >= match.OpeningStartTick;
            PresentOpening(match.Runner, started, (float)match.OpeningElapsed, match.OpeningRemaining,
                match.OpeningSkipVotes, match.OpeningConnectedPlayers, match.HasOpeningVote(match.Runner.LocalPlayer));
        }

        private void UpdateSalvageOpening()
        {
            var run = SalvageRunState.Instance;
            if (_salvage != run)
            {
                Cleanup(); _salvage = run; _voted = _reportedFailure = false;
            }
            if (run == null || run.Object == null || !run.Object.IsValid || !SalvageSite.IsActive
                || NetworkBootstrap.IsHostMigrationReconciliationPending)
            {
                Cleanup(); return;
            }
            if (!run.IsOpeningBlocked)
            {
                RevealGameplay();
                return;
            }
            if (run.OpeningState != OpeningCutsceneState.Playing || !run.LocalMapReady) return;
            if (!IsPlayable)
            {
                if (!_reportedFailure) { _reportedFailure = true; run.ReportOpeningUnavailable(); }
                return;
            }
            PresentOpening(run.Runner, run.OpeningStarted, (float)run.OpeningElapsed, run.OpeningRemaining,
                run.OpeningSkipVotes, run.OpeningConnectedPlayers, run.HasOpeningVote(run.Runner.LocalPlayer));
        }

        private void RevealGameplay()
        {
            if (_captured)
            {
                _releaseAudioVolume = _ambience != null ? _ambience.volume : 0f;
                RestoreGameplay(fadeAmbience: true);
                _revealStarted = Time.unscaledTime;
            }
            if (_revealStarted < 0) return;
            float sinceReveal = Time.unscaledTime - _revealStarted;
            float progress = sinceReveal / OpeningCutsceneRules.FadeSeconds;
            if (_ambience != null && _ambience.isPlaying)
            {
                _ambience.volume = _releaseAudioVolume * (1f - Mathf.Clamp01(sinceReveal / .20f));
                if (sinceReveal >= .20f || progress >= 1f) _ambience.Stop();
            }
            _presentation.FadeToGameplay(1f - progress);
            if (progress >= 1) { _presentation.Hide(); _revealStarted = -1f; }
        }

        private void PresentOpening(NetworkRunner runner, bool started, float elapsed, float remaining,
            int votes, int connected, bool voted)
        {
            CaptureGameplay(runner);
            if (!_captured) return;
            if (_definition.hidePlayers)
            {
                foreach (var camera in FindObjectsByType<Camera>(FindObjectsInactive.Exclude))
                    if (camera != _camera)
                    {
                        _cameras.TryAdd(camera, camera.enabled);
                        camera.enabled = false;
                    }
                // Include proxies, held props and any visuals attached during a late spawn.
                foreach (var movement in FindObjectsByType<NetworkPlayerMovement>(FindObjectsInactive.Exclude))
                    HidePlayerVisuals(movement.transform);
                foreach (var movement in FindObjectsByType<PlayerMovement>(FindObjectsInactive.Exclude))
                    HidePlayerVisuals(movement.transform);
            }
            if (_definition.sceneName == AlienHuntMission.SceneName)
            {
                foreach (var boss in FindObjectsByType<PurgeBossFeedback>(FindObjectsInactive.Exclude))
                    if (boss.gameObject.scene == gameObject.scene)
                        HideRenderers(boss.transform);
            }
            if (started)
            {
                if (!_playing)
                {
                    _director.timeUpdateMode = DirectorUpdateMode.Manual;
                    _director.Play(); _director.Pause(); _playing = true;
                    BeginAmbience(elapsed);
                }
                _director.time = Mathf.Min(elapsed, _definition.Duration - 0.001f);
                _director.Evaluate();
                _camera.enabled = true; _listener.enabled = true;
                if (_fillLight != null) _fillLight.enabled = true;
                // Finish at the local owned FPS pose, including that player's real spawn offset.
                if (!_definition.hidePlayers && _playerCamera != null && elapsed > _definition.Duration - 1.8f
                    && (_salvage == null || Quaternion.Angle(_camera.transform.rotation, _playerCamera.transform.rotation) < 65f))
                {
                    float blend = Mathf.SmoothStep(0, 1, (elapsed - (_definition.Duration - 1.8f)) / 1.2f);
                    _camera.transform.SetPositionAndRotation(Vector3.Lerp(_camera.transform.position, _playerCamera.transform.position, blend),
                        Quaternion.Slerp(_camera.transform.rotation, _playerCamera.transform.rotation, blend));
                }
            }
            int shot = _definition.ShotIndex(elapsed, out float shotTime);
            var cue = _definition.shots[shot];
            if (_fillLight != null) _fillLight.intensity = _fillIntensity * cue.FillAt(shotTime);
            if (started && shot != _lastShot)
            {
                // Seeking into a cinematic does not replay earlier audio cues.
                _lastShot = shot;
                SetShotVisuals(shot);
                var clip = cue.audioOverride != null ? cue.audioOverride : _catalog?.Find(cue.audioKey ?? string.Empty);
                if (_audio != null && _definition.soundtrack == null)
                {
                    _audio.Stop();
                    if (clip != null) _audio.PlayOneShot(clip, (_catalog != null ? _catalog.effectsVolume : 1f) * .28f);
                }
            }
            if (started) SampleShotMotion(shot, shotTime);
            _voted |= voted;
            bool space = Keyboard.current != null && Keyboard.current.spaceKey.isPressed;
            _hold = space && started && !_voted ? _hold + Time.unscaledDeltaTime : 0f;
            if (_hold >= _definition.holdToSkipSeconds) Vote();
            float fade = !started ? 1f : Mathf.Max(1f - elapsed / OpeningCutsceneRules.FadeSeconds,
                1f - remaining / OpeningCutsceneRules.FadeSeconds);
            if (started && _ambience != null)
            {
                bool threat = _definition.shots[shot].name is "Shot04_Threat" or "Shot04_UnknownThreat";
                float gain = _definition.soundtrack != null ? .9f : threat ? .045f : .15f;
                if (EchoProtocol.Voice.VoicePlayerBinding.AnyRemoteSpeaking) gain *= .55f;
                float target = gain * (1f - Mathf.Clamp01(fade));
                _ambience.volume = Mathf.MoveTowards(_ambience.volume, target, Time.unscaledDeltaTime * 3f);
                if (_definition.soundtrack != null && _ambience.isPlaying && elapsed < _ambience.clip.length
                    && Mathf.Abs(_ambience.timeSamples / (float)_ambience.clip.frequency - elapsed) > .35f)
                    _ambience.timeSamples = Mathf.Clamp((int)(elapsed * _ambience.clip.frequency), 0, _ambience.clip.samples - 1);
            }
            var current = _definition.shots[shot];
            string location = started && shot == 0 && elapsed < 4f
                ? GameLanguage.Choose(_definition.locationTitle, _definition.locationTitleEnglish) : null;
            _presentation.Show(started ? GameLanguage.Choose(current.subtitle, current.subtitleEnglish) : string.Empty,
                fade, votes, connected, _voted,
                _hold / Mathf.Max(0.2f, _definition.holdToSkipSeconds), location);
        }

        private void BeginAmbience(float elapsed)
        {
            if (_definition.soundtrack != null)
            {
                if (elapsed >= _definition.soundtrack.length) return;
                if (_ambience == null) _ambience = GameAudioRuntime.CreateSource(gameObject, false);
                _ambience.clip = _definition.soundtrack;
                _ambience.loop = false;
                _ambience.volume = 0f;
                _ambience.timeSamples = Mathf.Clamp((int)(elapsed * _ambience.clip.frequency), 0, _ambience.clip.samples - 1);
                _ambience.Play();
                AudioOwner = this;
                return;
            }
            string key = _definition.sceneName switch
            {
                LobbyMapCatalog.ExplorationScene => "atmosphere/flooded_water",
                AlienHuntMission.SceneName => "horror_ambience/tension_drone_loop",
                _ => "map_ambience/hvac_loop"
            };
            if (_catalog?.Find(key) == null) return;
            if (_ambience == null) _ambience = GameAudioRuntime.CreateSource(gameObject, false);
            GameAudioRuntime.Loop(_ambience, key, 0f);
            AudioOwner = this;
        }

        private void CaptureGameplay(NetworkRunner runner)
        {
            if (_captured) return;
            if (!runner.TryGetPlayerObject(runner.LocalPlayer, out var player)
                || player == null || !player.HasInputAuthority) return;
            var driver = FindAnyObjectByType<PlayerCamera>();
            if (driver == null || driver.Target != player.transform) return;
            _playerCamera = driver.GetComponent<Camera>();
            if (_playerCamera == null) return;
            _inputLock.Acquire(player.gameObject, unlockCursor: true);
            if (!_definition.hidePlayers)
            {
                foreach (var view in player.GetComponentsInChildren<PlayerFirstPersonVisibility>(true))
                {
                    _bodyViews[view] = view.IsCinematicView;
                    view.SetCinematicView(true);
                }
            }
            _cameras[_playerCamera] = _playerCamera.enabled; _playerCamera.enabled = false;
            foreach (var listener in FindObjectsByType<AudioListener>(FindObjectsInactive.Exclude))
            {
                if (listener == _listener) continue;
                _listeners[listener] = listener.enabled; listener.enabled = false;
            }
            foreach (var hud in FindObjectsByType<GameplayHUDManager>(FindObjectsInactive.Exclude))
            {
                var canvas = hud.GetComponent<Canvas>();
                if (canvas == null) continue;
                _hud[canvas] = canvas.enabled; canvas.enabled = false;
            }
            _captured = true;
        }

        private void HidePlayerVisuals(Transform player)
        {
            HideRenderers(player);
            foreach (var canvas in player.GetComponentsInChildren<Canvas>(true))
            {
                _hiddenPlayerCanvases.TryAdd(canvas, canvas.enabled);
                canvas.enabled = false;
            }
            foreach (var light in player.GetComponentsInChildren<Light>(true))
            {
                _hiddenPlayerLights.TryAdd(light, light.enabled);
                light.enabled = false;
            }
        }

        private void HideRenderers(Transform target)
        {
            foreach (var renderer in target.GetComponentsInChildren<Renderer>(true))
            {
                _hiddenRenderers.TryAdd(renderer, renderer.forceRenderingOff);
                renderer.forceRenderingOff = true;
            }
        }

        public void SetShotVisuals(int shot)
        {
            if (_shotVisuals == null) return;
            var activeVisual = shot >= 0 && shot < _shotVisuals.Length ? _shotVisuals[shot] : null;
            foreach (var visual in _shotVisuals)
                if (visual != null) visual.SetActive(visual == activeVisual);
        }

        public void SampleShotMotion(int shot, float shotTime)
        {
            var clip = _definition.shots[shot].visualLoop;
            if (clip != null && clip.length > 0f && _shotVisuals != null
                && shot < _shotVisuals.Length && _shotVisuals[shot] != null)
                clip.SampleAnimation(_shotVisuals[shot], Mathf.Repeat(shotTime, clip.length));
        }

        private void Vote()
        {
            if (_voted) return;
            if (_salvage != null && _salvage.Object != null && _salvage.Object.IsValid && _salvage.OpeningStarted)
            {
                _salvage.RequestOpeningSkip(); _voted = true;
                return;
            }
            if (_match == null || _match.OpeningState != OpeningCutsceneState.Playing) return;
            _match.RequestOpeningSkip(); _voted = true;
        }

        private void RestoreGameplay(bool fadeAmbience = false)
        {
            RestoreOpeningFog();
            SetShotVisuals(-1);
            if (_director != null) _director.Stop();
            if (_camera != null) _camera.enabled = false;
            if (_listener != null) _listener.enabled = false;
            if (_fillLight != null) _fillLight.enabled = false;
            if (_fillLight != null && _captured) _fillLight.intensity = _fillIntensity;
            if (_audio != null) _audio.Stop();
            if (_ambience != null && !fadeAmbience) _ambience.Stop();
            if (AudioOwner == this) AudioOwner = null;
            foreach (var entry in _cameras) if (entry.Key != null) entry.Key.enabled = entry.Value;
            foreach (var entry in _listeners) if (entry.Key != null) entry.Key.enabled = entry.Value;
            foreach (var entry in _hud) if (entry.Key != null) entry.Key.enabled = entry.Value;
            foreach (var entry in _bodyViews) if (entry.Key != null) entry.Key.SetCinematicView(entry.Value);
            foreach (var entry in _hiddenRenderers) if (entry.Key != null) entry.Key.forceRenderingOff = entry.Value;
            foreach (var entry in _hiddenPlayerCanvases) if (entry.Key != null) entry.Key.enabled = entry.Value;
            foreach (var entry in _hiddenPlayerLights) if (entry.Key != null) entry.Key.enabled = entry.Value;
            _cameras.Clear(); _listeners.Clear(); _hud.Clear();
            _bodyViews.Clear();
            _hiddenRenderers.Clear();
            _hiddenPlayerCanvases.Clear();
            _hiddenPlayerLights.Clear();
            _inputLock.Release();
            _captured = _playing = false; _hold = 0; _lastShot = -1;
        }

        public void Cleanup()
        {
            RestoreGameplay();
            if (_presentation != null) _presentation.Hide();
            _revealStarted = -1f;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= BeginOpeningCameraRendering;
            RenderPipelineManager.endCameraRendering -= EndOpeningCameraRendering;
            Cleanup();
        }
        private void OnDestroy()
        {
            Cleanup();
            if (_presentation != null) _presentation.SkipRequested -= Vote;
        }
    }
}
