using System;
using System.Collections.Generic;
using EchoProtocol.Api;
using EchoProtocol.Profile;
using UnityEngine;

namespace EchoProtocol.Auth
{
  public enum SessionRestoreState
  {
    None,
    Succeeded,
    FailedUnauthorized,
    FailedNetwork
  }

  public class AuthRuntime : MonoBehaviour
  {
    private const string RuntimeObjectName = "AuthRuntime";
    private const string ConfigurationResourcePath = "ApiConfiguration";

    private static AuthRuntime _instance;

    [SerializeField] private ApiConfiguration configuration;

    private ApiClient _apiClient;
    private AuthApiService _authService;
    private PlayerProfileApiService _playerProfileService;
    private bool _initialized;
    private readonly List<PendingTiming> _timings = new();
    private bool _sendingTiming;
    private string _qualityUser;
    private GameQualityWindow _quality = new();
    private readonly Queue<GameQualityWindow> _qualityBuffer = new();
    private double _hostSeconds, _clientSeconds;

    [Serializable] private sealed class GameHeartbeat { public string sessionId; }
    [Serializable] private sealed class QualityHeartbeat
    {
      public string sessionId;
      public GameQualityWindow quality;
    }

    [Serializable] private sealed class GameQualityWindow
    {
      public string windowId, buildId, version;
      public int hostFrames, hostMilliseconds, clientFrames, clientMilliseconds, pingSamples, pingMilliseconds;
      public List<int> pingValues = new(20);
      public int joinAttempts, joinFailures, createFailures, matchInterruptions, reconnectFailures;

      public bool HasData => hostFrames > 0 || clientFrames > 0 || pingSamples > 0 || joinAttempts > 0
        || createFailures > 0 || matchInterruptions > 0 || reconnectFailures > 0;
    }
    [Serializable] private sealed class TimingStart { public string attemptId, kind; }
    [Serializable] private sealed class TimingEnd { public string attemptId, kind, outcome; public int durationMilliseconds; }

    private sealed class PendingTiming
    {
      public Guid MatchId, AttemptId;
      public string UserId, Kind, Outcome;
      public int DurationMilliseconds;
      public double ExpiresAt, RetryAt;
    }

    public static AuthRuntime Instance => _instance;
    public SessionRestoreState RestoreState { get; private set; } = SessionRestoreState.None;
    public ApiConfiguration Configuration => configuration;
    public ApiClient Client => _apiClient;
    public AuthApiService AuthService => _authService;
    public PlayerProfileApiService PlayerProfileService => _playerProfileService;
    public bool IsInitialized => _initialized;

    public static AuthRuntime EnsureExists()
    {
      if (_instance != null && _instance._initialized)
      {
        return _instance;
      }

      var existing = FindAnyObjectByType<AuthRuntime>();
      if (existing != null)
      {
        if (_instance != null && _instance != existing)
        {
          Destroy(existing.gameObject);
        }
        else
        {
          _instance = existing;
        }
      }

      if (_instance == null)
      {
        var go = new GameObject(RuntimeObjectName);
        _instance = go.AddComponent<AuthRuntime>();
      }

      _instance.InitializeInternal();
      return _instance;
    }

    private void Awake()
    {
      if (_instance != null && _instance != this)
      {
        Destroy(gameObject);
        return;
      }

      _instance = this;
      DontDestroyOnLoad(gameObject);
    }

    private void InitializeInternal()
    {
      if (_initialized)
      {
        return;
      }

      if (configuration == null)
      {
        configuration = Resources.Load<ApiConfiguration>(ConfigurationResourcePath);
      }

      if (configuration == null)
      {
        configuration = ScriptableObject.CreateInstance<ApiConfiguration>();
      }

      _apiClient = GetComponent<ApiClient>();
      if (_apiClient == null)
      {
        _apiClient = gameObject.AddComponent<ApiClient>();
      }

      _authService = GetComponent<AuthApiService>();
      if (_authService == null)
      {
        _authService = gameObject.AddComponent<AuthApiService>();
      }

      _apiClient.Initialize(configuration);
      StartCoroutine(SendGameHeartbeats());
      _authService.Initialize(_apiClient);
      _playerProfileService = new PlayerProfileApiService(_apiClient);
      _initialized = true;
    }

    public void SetRestoreState(SessionRestoreState state)
    {
      RestoreState = state;
    }
    private System.Collections.IEnumerator SendGameHeartbeats()
    {
      string lastUser = null;
      string sessionId = null;
      float nextHeartbeat = 0f;
      var interval = new WaitForSecondsRealtime(1f);
      while (true)
      {
        if (!AuthSession.IsAuthenticated)
        {
          lastUser = null;
          ResetQuality(null);
        }
        else
        {
          if (lastUser != AuthSession.CurrentUserId)
          {
            lastUser = AuthSession.CurrentUserId;
            ResetQuality(lastUser);
            sessionId = Guid.NewGuid().ToString("D");
            nextHeartbeat = 0f;
          }
          if (sessionId != null && Time.realtimeSinceStartup >= nextHeartbeat)
          {
            nextHeartbeat = Time.realtimeSinceStartup + 30f;
            SendHeartbeat(sessionId);
          }
          FlushTiming(lastUser);
        }
        yield return interval;
      }
    }

    private void ResetQuality(string user)
    {
      if (user == _qualityUser) return;
      _qualityUser = user;
      _qualityBuffer.Clear();
      _quality = new GameQualityWindow();
      _hostSeconds = _clientSeconds = 0;
    }

    private void SendHeartbeat(string sessionId)
    {
      if (!Application.isEditor && Guid.TryParse(Application.buildGUID, out var buildId))
        SealQualityWindow(buildId, Application.version);
      _quality = new GameQualityWindow();
      _hostSeconds = _clientSeconds = 0;
      var window = _qualityBuffer.TryPeek(out var pending) ? pending : null;
      const string path = "/api/auth/game-heartbeat";
      if (window == null)
      {
        _apiClient.PostJson<GameHeartbeat, ApiResponse<bool>>(path, new GameHeartbeat { sessionId = sessionId }, true, _ => { });
        return;
      }

      _apiClient.PostJson<QualityHeartbeat, ApiResponse<bool>>(path,
        new QualityHeartbeat { sessionId = sessionId, quality = window }, true, result =>
        {
          if ((result.IsSuccess || result.StatusCode is >= 400 and < 500 and not (408 or 429))
              && _qualityBuffer.TryPeek(out var first) && first == window)
            _qualityBuffer.Dequeue();
        });
    }

    private void SealQualityWindow(Guid buildId, string version)
    {
      if (!_quality.HasData || buildId == Guid.Empty) return;
      _quality.windowId = Guid.NewGuid().ToString("D");
      _quality.buildId = buildId.ToString("D");
      _quality.version = version;
      _quality.hostMilliseconds = _quality.hostFrames == 0 ? 0 : Math.Max(1, (int)Math.Round(_hostSeconds * 1000));
      _quality.clientMilliseconds = _quality.clientFrames == 0 ? 0 : Math.Max(1, (int)Math.Round(_clientSeconds * 1000));
      if (_qualityBuffer.Count == 4) _qualityBuffer.Dequeue();
      _qualityBuffer.Enqueue(_quality);
    }

    internal void ObserveMatchFrame(bool host, float deltaSeconds)
    {
      if (_qualityUser == null || _qualityUser != AuthSession.CurrentUserId
          || !(deltaSeconds > 0 && deltaSeconds <= 1) || _hostSeconds + _clientSeconds + deltaSeconds > 35)
        return;
      if (host)
      {
        _quality.hostFrames++;
        _hostSeconds += deltaSeconds;
      }
      else
      {
        _quality.clientFrames++;
        _clientSeconds += deltaSeconds;
      }
    }

    internal void ObserveMatchPing(double seconds)
    {
      if (_qualityUser == null || _qualityUser != AuthSession.CurrentUserId
          || double.IsNaN(seconds) || seconds <= 0 || seconds > 3 || _quality.pingSamples >= 20)
        return;
      var milliseconds = Math.Max(1, (int)Math.Round(seconds * 1000));
      _quality.pingSamples++;
      _quality.pingMilliseconds += milliseconds;
      _quality.pingValues.Add(milliseconds);
    }

    internal void ObserveRoomConnection(bool isHost, bool enteredRoom)
    {
      if (_qualityUser == null || _qualityUser != AuthSession.CurrentUserId) return;
      if (isHost)
      {
        if (!enteredRoom && _quality.createFailures < 60) _quality.createFailures++;
      }
      else if (_quality.joinAttempts < 60)
      {
        _quality.joinAttempts++;
        if (!enteredRoom) _quality.joinFailures++;
      }
    }

    internal void ObserveMatchInterruption(bool recoveryFailed)
    {
      if (_qualityUser == null || _qualityUser != AuthSession.CurrentUserId) return;
      if (recoveryFailed)
      {
        if (_quality.reconnectFailures < 60) _quality.reconnectFailures++;
      }
      else if (_quality.matchInterruptions < 60) _quality.matchInterruptions++;
    }

    internal void QueueMatchTiming(string userId, Guid matchId, Guid attemptId, string kind, string outcome,
      int durationMilliseconds)
    {
      if (_timings.Count >= 32) _timings.RemoveAt(0);
      _timings.Add(new PendingTiming
      {
        UserId = userId, MatchId = matchId, AttemptId = attemptId, Kind = kind, Outcome = outcome,
        DurationMilliseconds = durationMilliseconds, ExpiresAt = Time.realtimeSinceStartupAsDouble + 120
      });
    }

    private void FlushTiming(string userId)
    {
      if (_sendingTiming) return;
      var now = Time.realtimeSinceStartupAsDouble;
      _timings.RemoveAll(item => item.UserId != userId || item.ExpiresAt <= now);
      var timing = _timings.Find(item => item.RetryAt <= now);
      if (timing == null) return;

      _sendingTiming = true;
      var path = $"/api/matches/{timing.MatchId:D}/client-timings";
      void Completed(ApiResult<ApiResponse<bool>> result)
      {
        _sendingTiming = false;
        if (result.IsSuccess || result.StatusCode is >= 400 and < 500 and not (408 or 429))
          _timings.Remove(timing);
        else
          timing.RetryAt = Time.realtimeSinceStartupAsDouble + 5;
      }
      if (timing.Outcome == null)
        _apiClient.PostJson<TimingStart, ApiResponse<bool>>(path,
          new TimingStart { attemptId = timing.AttemptId.ToString("D"), kind = timing.Kind }, true, Completed);
      else
        _apiClient.PostJson<TimingEnd, ApiResponse<bool>>(path, new TimingEnd
        {
          attemptId = timing.AttemptId.ToString("D"), kind = timing.Kind, outcome = timing.Outcome,
          durationMilliseconds = timing.DurationMilliseconds
        }, true, Completed);
    }
  }

  internal sealed class ClientMatchTiming
  {
    private readonly Guid _attemptId = Guid.NewGuid();
    private readonly string _userId = AuthSession.CurrentUserId;
    private readonly double _startedAt = Time.realtimeSinceStartupAsDouble;
    private readonly Guid _matchId;
    private readonly string _kind;

    private ClientMatchTiming(Guid matchId, string kind)
    {
      _matchId = matchId;
      _kind = kind;
      AuthRuntime.Instance?.QueueMatchTiming(_userId, _matchId, _attemptId, _kind, null, 0);
    }

    internal static ClientMatchTiming Begin(Guid matchId, string kind) =>
      matchId == Guid.Empty || !AuthSession.IsAuthenticated ? null : new ClientMatchTiming(matchId, kind);

    internal static void Finish(ref ClientMatchTiming timing, string outcome)
    {
      var current = timing;
      timing = null;
      if (current == null || current._userId != AuthSession.CurrentUserId) return;
      var elapsed = (Time.realtimeSinceStartupAsDouble - current._startedAt) * 1000;
      if (elapsed is < 0 or > 900000) return;
      AuthRuntime.Instance?.QueueMatchTiming(current._userId, current._matchId, current._attemptId,
        current._kind, outcome, (int)Math.Round(elapsed));
    }
  }
}
