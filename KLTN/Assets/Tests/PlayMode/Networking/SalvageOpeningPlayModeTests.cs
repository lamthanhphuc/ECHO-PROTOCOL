#if UNITY_EDITOR
using System;
using System.Collections;
using System.IO;
using System.Reflection;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

public sealed class SalvageOpeningPlayModeTests
{
    private const string SceneName = "Salvage_SciFi";
    private NetworkRunner _runner;
    private Scene _scene, _previousScene;
    private bool _loadedScene;
    private PropertyInfo _userId;
    private string _previousUser, _checkpointPath;

    [UnityTest]
    public IEnumerator FreshRunPlaysAndSkipsOnce_ThenCheckpointReturnsDirectlyToBase()
    {
        _previousScene = SceneManager.GetActiveScene();
        _scene = SceneManager.GetSceneByName(SceneName);
        if (!_scene.isLoaded)
        {
            yield return SceneManager.LoadSceneAsync(SceneName, LoadSceneMode.Additive);
            _scene = SceneManager.GetSceneByName(SceneName);
            _loadedScene = true;
        }
        SceneManager.SetActiveScene(_scene);

        // Isolate the checkpoint from any real account or existing test save.
        var user = Guid.NewGuid().ToString("D");
        _userId = GameType("EchoProtocol.Auth.AuthSession").GetProperty("CurrentUserId");
        _previousUser = (string)_userId.GetValue(null);
        _userId.SetValue(null, user);

        _runner = new GameObject("Salvage Opening Test Runner").AddComponent<NetworkRunner>();
        var started = _runner.StartGame(new StartGameArgs { GameMode = GameMode.Single });
        yield return WaitUntil(() => started.IsCompleted, "The local Fusion runner did not start.");
        Assert.That(started.Result.Ok, Is.True, started.Result.ToString());

        var site = Object.FindAnyObjectByType(GameType("EchoProtocol.Salvage.SalvageSite")) as Component;
        Assert.That(site, Is.Not.Null);
        var spawn = (Transform)site.GetType().GetField("CrewSpawn").GetValue(site);
        var playerPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/PlayerNetwork.prefab");
        var player = _runner.Spawn(playerPrefab.GetComponent<NetworkObject>(), spawn.position, spawn.rotation, _runner.LocalPlayer);
        _runner.SetPlayerObject(_runner.LocalPlayer, player);
        var playerState = player.GetComponent(GameType("EchoProtocol.Networking.LobbyPlayerState"));
        playerState.GetType().GetMethod("ApplyVerifiedBackendIdentity").Invoke(playerState, new object[] { user, Guid.Empty });
        playerState.GetType().GetMethod("InitializeAuthoritativeSelection").Invoke(playerState, new object[] { 0, 0, true });
        playerState.GetType().GetMethod("MarkGameplaySpawnReadyAuthoritative").Invoke(playerState, null);

        site.GetType().GetMethod("EnterGameplay").Invoke(site, null);
        var gameplayCamera = Object.FindAnyObjectByType(GameType("PlayerCamera")) as Component;
        Assert.That(gameplayCamera, Is.Not.Null);
        gameplayCamera.GetType().GetMethod("SetTarget", new[] { typeof(Transform) })
            .Invoke(gameplayCamera, new object[] { player.transform });

        var runPrefab = (NetworkObject)site.GetType().GetField("RunPrefab").GetValue(site);
        var runType = GameType("EchoProtocol.Salvage.SalvageRunState");
        var freshObject = _runner.Spawn(runPrefab, spawn.position);
        var fresh = freshObject.GetComponent(runType);
        _checkpointPath = (string)runType.GetProperty("CheckpointPath", BindingFlags.Instance | BindingFlags.NonPublic)
            .GetValue(fresh);
        Assert.That((bool)(NetworkBool)Read(fresh, "HasFreshOpening"), Is.True);
        Assert.That(Read(fresh, "IsOpeningBlocked"), Is.True);
        Assert.That(Read(fresh, "Phase").ToString(), Is.EqualTo("Base"));
        Assert.That(((TickTimer)Read(fresh, "DayTimer")).IsRunning, Is.False);

        yield return WaitUntil(() => (bool)Read(fresh, "OpeningStarted"), "The new-run opening did not start.");
        var controller = Object.FindAnyObjectByType(GameType("EchoProtocol.Cinematics.OpeningCutsceneController")) as Component;
        var cinematicCamera = (Camera)Read(controller, "CinematicCamera");
        yield return WaitUntil(() => cinematicCamera.enabled, "The local cinematic camera did not take over.");
        var soundtrack = Array.Find(controller.GetComponents<AudioSource>(),
            source => source.clip != null && source.clip.name == "Opening-Salvage_SciFi");
        Assert.That(soundtrack, Is.Not.Null);
        yield return WaitUntil(() => soundtrack.isPlaying && soundtrack.volume > .04f,
            "The Opening soundtrack did not fade in.");
        runType.GetMethod("RequestOpeningSkip").Invoke(fresh, null);
        yield return WaitUntil(() => !(bool)Read(fresh, "IsOpeningBlocked"), "Solo skip did not release the base.", 4f);
        yield return WaitUntil(() => !cinematicCamera.enabled, "The cinematic camera was not released.");
        yield return WaitUntil(() => !soundtrack.isPlaying, "The skipped Opening soundtrack did not stop.", 2f);
        Assert.That(gameplayCamera.GetComponent<Camera>().enabled, Is.True);
        Assert.That(Read(fresh, "OpeningState").ToString(), Is.EqualTo("Completed"));
        Assert.That(((TickTimer)Read(fresh, "DayTimer")).IsRunning, Is.False);
        int seed = (int)Read(fresh, "RunSeed");
        runType.GetMethod("SaveCheckpoint", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(fresh, new object[] { true });
        Assert.That(File.Exists(_checkpointPath), Is.True, "The isolated checkpoint was not written.");
        _runner.Despawn(freshObject);

        var resumed = _runner.Spawn(runPrefab, spawn.position).GetComponent(runType);
        Assert.That((int)Read(resumed, "RunSeed"), Is.EqualTo(seed), "The checkpoint branch must restore the saved run.");
        Assert.That((bool)(NetworkBool)Read(resumed, "HasFreshOpening"), Is.False);
        Assert.That(Read(resumed, "IsOpeningBlocked"), Is.False);
        yield return null;
        Assert.That(cinematicCamera.enabled, Is.False);
        Assert.That(soundtrack.isPlaying, Is.False);
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        if (_runner != null && _runner.IsRunning)
        {
            var stopped = _runner.Shutdown();
            while (!stopped.IsCompleted) yield return null;
        }
        if (_runner != null) Object.Destroy(_runner.gameObject);
        _userId?.SetValue(null, _previousUser);
        if (!string.IsNullOrEmpty(_checkpointPath))
            foreach (string suffix in new[] { "", ".bak", ".tmp" })
                File.Delete(_checkpointPath + suffix);
        if (_previousScene.isLoaded) SceneManager.SetActiveScene(_previousScene);
        if (_loadedScene && _scene.isLoaded) yield return SceneManager.UnloadSceneAsync(_scene);
    }

    private static IEnumerator WaitUntil(Func<bool> condition, string message, float seconds = 20f)
    {
        float deadline = Time.realtimeSinceStartup + seconds;
        while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.That(condition(), Is.True, message);
    }

    private static Type GameType(string name) => Type.GetType(name + ", Assembly-CSharp", true);
    private static object Read(Component target, string name) => target.GetType().GetProperty(name).GetValue(target);
}
#endif
