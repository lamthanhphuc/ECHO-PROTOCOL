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
        var scannerGate = runType.GetMethod("CanUseScanner");
        var basePosition = player.transform.position;
        var outsidePosition = basePosition + Vector3.forward * 1000f;
        Assert.That(scannerGate.Invoke(fresh, new object[] { basePosition }), Is.False);
        Assert.That(scannerGate.Invoke(fresh, new object[] { outsidePosition }), Is.False,
            "A position outside the base must not unlock the scanner before departure.");
        var phaseCode = runType.GetProperty("PhaseCode");
        var originalPhase = phaseCode.GetValue(fresh);
        try
        {
            var phaseType = runType.GetProperty("Phase").PropertyType;
            phaseCode.SetValue(fresh, Convert.ToInt32(Enum.Parse(phaseType, "InDay")));
            Assert.That(scannerGate.Invoke(fresh, new object[] { basePosition }), Is.False,
                "The scanner must remain closed inside the base even during a recovery day.");
            Assert.That(scannerGate.Invoke(fresh, new object[] { outsidePosition }), Is.True);
        }
        finally { phaseCode.SetValue(fresh, originalPhase); }

        var select = Enum.Parse(GameType("EchoProtocol.Salvage.SalvageCommand"), "Select");
        var request = runType.GetMethod("Request");
        var equipmentSelected = runType.GetMethod("IsEquipmentSelected");
        bool EquipmentSelected() => (bool)equipmentSelected.Invoke(null, new object[] { player.gameObject });
        for (int cargoSlot = 0; cargoSlot < 4; cargoSlot++)
        {
            request.Invoke(fresh, new object[] { select, 4, 0 });
            yield return WaitUntil(EquipmentSelected, "Selecting slot 5 must draw the equipment.");
            request.Invoke(fresh, new object[] { select, cargoSlot, 0 });
            yield return WaitUntil(() => !EquipmentSelected(), "Selecting a cargo slot must stow the equipment.");
        }

        request.Invoke(fresh, new object[] { select, 4, 0 });
        yield return WaitUntil(EquipmentSelected, "The medkit slot must be selected for revival.");
        var interactor = player.GetComponent(GameType("EchoProtocol.Networking.NetworkPlayerInteractor"));
        var consumeAid = interactor.GetType().GetMethod("ConsumeFirstAidReviveAuthoritative");
        var equip = playerState.GetType().GetMethod("SetGameplayToolId", new[] { typeof(int), typeof(int) });
        try
        {
            phaseCode.SetValue(fresh, Convert.ToInt32(Enum.Parse(runType.GetProperty("Phase").PropertyType, "InDay")));
            foreach (int size in new[] { 1, 2 })
            {
                equip.Invoke(playerState, new object[] { 3, size });
                Assert.That(consumeAid.Invoke(interactor, new object[] { playerState }), Is.True);
                Assert.That(Read(playerState, "ToolId"), Is.Zero);
                Assert.That(Read(playerState, "TeamToolUsesRemaining"), Is.Zero);
                Assert.That(consumeAid.Invoke(interactor, new object[] { playerState }), Is.False);
            }
        }
        finally { phaseCode.SetValue(fresh, originalPhase); }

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

public sealed class SalvageCoopCommandPlayModeTests
{
    private const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private NetworkRunner _host, _client;
    private NetworkProjectConfig _config;
    private NetworkProjectConfig.PeerModes _previousPeerMode;
    private Scene _scene, _previousScene;
    private PropertyInfo _userId, _isAuthenticated;
    private bool _savedAuthenticated;
    private string _savedUser, _checkpointPath;

    [UnityTest, Explicit("Requires a configured Photon Fusion application and two peers.")]
    public IEnumerator HostAndClientCanGiveUpAndOnlyTheCurrentDayCanBeEnded()
    {
        _previousScene = SceneManager.GetActiveScene();
        _scene = SceneManager.CreateScene("Salvage_SciFi");
        Assert.That(SceneManager.SetActiveScene(_scene), Is.True);
        var site = new GameObject("Salvage test base").AddComponent(GameType("EchoProtocol.Salvage.SalvageSite"));
        foreach (string field in new[] { "CrewSpawn", "ReturnPoint", "TerminalPoint" })
            site.GetType().GetField(field).SetValue(site, site.transform);
        var station = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Salvage/Resources/Salvage/SalvageStation.prefab");
        site.GetType().GetField("StationPrefab").SetValue(site, station.GetComponent<NetworkObject>());
        var floor = GameObject.CreatePrimitive(PrimitiveType.Cube);
        floor.transform.position = Vector3.down * .5f;
        floor.transform.localScale = new Vector3(100, 1, 100);

        string owner = Guid.NewGuid().ToString("D");
        _userId = GameType("EchoProtocol.Auth.AuthSession").GetProperty("CurrentUserId");
        _savedUser = (string)_userId.GetValue(null);
        _userId.SetValue(null, owner);
        _isAuthenticated = GameType("EchoProtocol.Auth.AuthSession").GetProperty("IsAuthenticated");
        _savedAuthenticated = (bool)_isAuthenticated.GetValue(null);
        _isAuthenticated.SetValue(null, true);

        _config = NetworkProjectConfig.Global;
        _previousPeerMode = _config.PeerMode;
        _config.PeerMode = NetworkProjectConfig.PeerModes.Multiple;
        string room = "salvage-command-qa-" + Guid.NewGuid().ToString("N");
        var peerScene = SceneRef.FromIndex(SceneUtility.GetBuildIndexByScenePath("Assets/Scenes/AfterCredit.unity"));
        _host = new GameObject("Salvage test host").AddComponent<NetworkRunner>();
        var hostStart = _host.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Host, SessionName = room, Config = _config, IsVisible = false, PlayerCount = 2, Scene = peerScene
        });
        yield return WaitFor(() => hostStart.IsCompleted, "Fusion host start");
        Assert.That(hostStart.Result.Ok, Is.True, hostStart.Result.ToString());

        _client = new GameObject("Salvage test client").AddComponent<NetworkRunner>();
        var clientStart = _client.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Client, SessionName = room, Config = _config, EnableClientSessionCreation = false, Scene = peerScene
        });
        yield return WaitFor(() => clientStart.IsCompleted, "Fusion client start");
        Assert.That(clientStart.Result.Ok, Is.True, clientStart.Result.ToString());
        Assert.That(_client.IsServer, Is.False);
        yield return WaitFor(() => !_host.IsSceneManagerBusy && !_client.IsSceneManagerBusy, "peer scenes loaded");
        SceneManager.SetActiveScene(_scene);
        _host.MoveToRunnerScene(floor);

        var hostPlayer = SpawnPlayer(_host.LocalPlayer, owner, Vector3.zero);
        var clientPlayer = SpawnPlayer(_client.LocalPlayer, Guid.NewGuid().ToString("D"), Vector3.right * 2);
        var runType = GameType("EchoProtocol.Salvage.SalvageRunState");
        var runPrefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Salvage/Resources/Salvage/SalvageRun.prefab");
        var hostObject = _host.Spawn(runPrefab.GetComponent<NetworkObject>(), Vector3.zero);
        var hostRun = hostObject.GetComponent(runType);
        _checkpointPath = (string)runType.GetProperty("CheckpointPath", InstanceMembers).GetValue(hostRun);
        NetworkObject clientObject = null;
        yield return WaitFor(() => _client.TryFindObject(hostObject.Id, out clientObject), "client run replica");
        var clientRun = clientObject.GetComponent(runType);
        var lifeType = GameType("EchoProtocol.Networking.NetworkPlayerLifeState");
        var hostLife = hostPlayer.GetComponent(lifeType);
        var clientHostLife = clientPlayer.GetComponent(lifeType);
        NetworkObject clientProxy = null;
        yield return WaitFor(() => _client.TryFindObject(clientPlayer.Id, out clientProxy), "client player replica");
        var clientLife = clientProxy.GetComponent(lifeType);
        Assert.That(clientProxy.HasInputAuthority, Is.True);

        var ledger = runType.GetField("_ledger", InstanceMembers).GetValue(hostRun);
        Assert.That(Call(ledger, "Depart", 2), Is.True);
        runType.GetProperty("DayTimer", InstanceMembers).SetValue(hostRun, TickTimer.CreateFromSeconds(_host, 90));
        runType.GetProperty("MapRevision", InstanceMembers).SetValue(hostRun, 1);
        Call(hostRun, "Publish");
        yield return WaitFor(() => (int)Call(clientRun, "Seat", _client.LocalPlayer) >= 0
            && Read(clientRun, "Phase").ToString() == "InDay", "client active day and seat");
        int day = (int)Read(clientRun, "Cycle");
        int map = (int)Read(clientRun, "MapRevision");

        Call(clientRun, "RequestDemoCommand", "quota near");
        yield return WaitFor(() => (int)Read(clientRun, "SoldThisCycle") == (int)Read(clientRun, "Quota") - 1,
            "client demo request applied by host and replicated");
        Assert.That((bool)(NetworkBool)Read(hostRun, "DemoAssistanceUsed"), Is.True);
        Assert.That((bool)(NetworkBool)Read(clientRun, "DemoAssistanceUsed"), Is.True);

        Call(clientLife, "RequestDebugGodModeToggle");
        yield return WaitFor(() => (NetworkBool)Read(clientLife, "DebugGodMode"), "client God Mode replicated");
        Assert.That((bool)(NetworkBool)Read(hostLife, "DebugGodMode"), Is.False);
        Call(clientLife, "RequestDebugGodModeToggle");
        yield return WaitFor(() => !(NetworkBool)Read(clientLife, "DebugGodMode"), "client God Mode toggled off");

        Send(clientRun, "Return", day, map - 1);
        yield return new WaitForSecondsRealtime(.35f);
        Assert.That(Read(hostRun, "Phase").ToString(), Is.EqualTo("InDay"), "A stale confirmation ended a different map.");
        Send(clientRun, "GiveUpRescue", (int)(uint)Read(clientLife, "TransitionOrdinal"), map);
        yield return new WaitForSecondsRealtime(.35f);
        Assert.That(Read(clientHostLife, "Status").ToString(), Is.EqualTo("Alive"));

        var outside = new Vector3(18, .2f, 0);
        var characterController = Array.Find(clientPlayer.GetComponents<Component>(), item => item != null
            && item.GetType().FullName == "Fusion.NetworkCharacterController");
        Assert.That(characterController, Is.Not.Null);
        Call(characterController, "Teleport", (Vector3?)outside, (Quaternion?)Quaternion.identity);
        Assert.That(runType.GetMethod("ProtectedFromEnemies").Invoke(null, new object[] { clientPlayer.gameObject }), Is.False);
        Call(clientHostLife, "CommitDown", "SALVAGE_TEST", outside);
        yield return WaitFor(() => (bool)Read(clientLife, "IsDowned"), "client downed replication");
        Assert.That(runType.GetMethod("ProtectedFromEnemies").Invoke(null, new object[] { clientPlayer.gameObject }), Is.True);
        Send(hostRun, "Return", day, map);
        yield return new WaitForSecondsRealtime(.35f);
        Assert.That(Read(hostRun, "Phase").ToString(), Is.EqualTo("InDay"), "A downed teammate was skipped before giving up.");

        int downing = unchecked((int)(uint)Read(clientLife, "TransitionOrdinal"));
        Send(clientRun, "GiveUpRescue", downing - 1, map);
        yield return new WaitForSecondsRealtime(.35f);
        Assert.That(Read(clientHostLife, "IsDowned"), Is.True);
        Send(clientRun, "GiveUpRescue", downing, map);
        yield return WaitFor(() => (bool)Read(clientLife, "IsEliminated"), "client spectating transition replicated");
        Assert.That(Read(clientHostLife, "LastTransitionCause").ToString(), Is.EqualTo("GaveUpRescue"));
        Assert.That(Read(hostLife, "IsEliminated"), Is.False);

        Send(hostRun, "Return", day, map);
        yield return WaitFor(() => Read(clientRun, "Phase").ToString() == "DaySummary", "host end day replicated");
        yield return WaitFor(() => (bool)Read(clientLife, "CanInitiateAction"), "client respawn at base");
        Assert.That((float)Read(clientLife, "Health"), Is.EqualTo(10).Within(.1f));

        ledger.GetType().GetProperty("SoldThisCycle", InstanceMembers).SetValue(ledger, Read(hostRun, "Quota"));
        Assert.That(Call(ledger, "Depart", 2), Is.True);
        runType.GetProperty("DayTimer", InstanceMembers).SetValue(hostRun, TickTimer.CreateFromSeconds(_host, 90));
        runType.GetProperty("MapRevision", InstanceMembers).SetValue(hostRun, 2);
        Call(hostRun, "Publish");
        yield return WaitFor(() => Read(clientRun, "Phase").ToString() == "InDay"
            && (int)Read(clientRun, "MapRevision") == 2, "second day replicated");
        NetworkObject hostProxy = null;
        yield return WaitFor(() => _client.TryFindObject(hostPlayer.Id, out hostProxy), "host player replica");
        var hostClientLife = hostProxy.GetComponent(lifeType);
        Call(hostLife, "CommitDown", "SALVAGE_TEST", hostPlayer.transform.position);
        yield return WaitFor(() => (bool)Read(hostClientLife, "IsDowned"), "host downed replication");
        Send(hostRun, "GiveUpRescue", unchecked((int)(uint)Read(hostLife, "TransitionOrdinal")), 2);
        yield return WaitFor(() => (bool)Read(hostClientLife, "IsEliminated"), "downed host can give up");
        Assert.That(Read(clientLife, "IsEliminated"), Is.False);

        var canvas = new GameObject("Salvage confirmation test", typeof(RectTransform), typeof(Canvas));
        var hud = (UnityEngine.Behaviour)canvas.AddComponent(GameType("EchoProtocol.Salvage.SalvageHUD"));
        hud.enabled = false;
        hud.GetType().GetField("_run", InstanceMembers).SetValue(hud, clientRun);
        var feedback = GameType("EchoProtocol.UI.GameUIFeedback").GetProperty("Instance").GetValue(null);
        var modal = (GameObject)feedback.GetType().GetField("_modal", InstanceMembers).GetValue(feedback);
        Call(hud, "DepartOrReturn");
        Assert.That(modal.activeSelf, Is.True, "End day opens a confirmation.");
        Call(feedback, "Complete", false);
        yield return new WaitForSecondsRealtime(.35f);
        Assert.That(Read(hostRun, "Phase").ToString(), Is.EqualTo("InDay"), "Cancel must keep the day running.");
        Call(hud, "DepartOrReturn");
        Assert.That(modal.activeSelf, Is.True);
        Call(feedback, "Complete", true);
        yield return WaitFor(() => Read(clientRun, "Phase").ToString() == "DaySummary", "client end day replicated");
        yield return WaitFor(() => (bool)Read(hostClientLife, "CanInitiateAction"), "host respawn at base");
        Assert.That((float)Read(hostClientLife, "Health"), Is.EqualTo(10).Within(.1f));
    }

    [UnityTearDown]
    public IEnumerator Cleanup()
    {
        foreach (var runner in new[] { _client, _host })
        {
            if (runner == null) continue;
            if (runner.IsRunning)
            {
                var shutdown = runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }
            if (runner != null) Object.Destroy(runner.gameObject);
        }
        if (_config != null) _config.PeerMode = _previousPeerMode;
        _userId?.SetValue(null, _savedUser);
        _isAuthenticated?.SetValue(null, _savedAuthenticated);
        if (!string.IsNullOrEmpty(_checkpointPath))
            foreach (string suffix in new[] { "", ".bak", ".tmp" })
                File.Delete(_checkpointPath + suffix);
        if (_previousScene.isLoaded) SceneManager.SetActiveScene(_previousScene);
        if (_scene.isLoaded) yield return SceneManager.UnloadSceneAsync(_scene);
    }

    private NetworkObject SpawnPlayer(PlayerRef actor, string user, Vector3 position)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefabs/PlayerNetwork.prefab");
        var player = _host.Spawn(prefab.GetComponent<NetworkObject>(), position, Quaternion.identity, actor);
        _host.SetPlayerObject(actor, player);
        var state = player.GetComponent(GameType("EchoProtocol.Networking.LobbyPlayerState"));
        Call(state, "ApplyVerifiedBackendIdentity", user, Guid.Empty);
        Call(state, "InitializeAuthoritativeSelection", 0, 0, true);
        Call(state, "MarkGameplaySpawnReadyAuthoritative");
        return player;
    }

    private static void Send(Component run, string command, int argument, int serial) =>
        Call(run, "Request", Enum.Parse(GameType("EchoProtocol.Salvage.SalvageCommand"), command), argument, serial);

    private static IEnumerator WaitFor(Func<bool> predicate, string operation)
    {
        float deadline = Time.realtimeSinceStartup + 35f;
        while (!predicate() && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.That(predicate(), Is.True, operation);
    }

    private static Type GameType(string name) => Type.GetType(name + ", Assembly-CSharp", true);
    private static object Read(object target, string name) => target.GetType().GetProperty(name, InstanceMembers).GetValue(target);
    private static object Call(object target, string name, params object[] args) =>
        target.GetType().GetMethod(name, InstanceMembers).Invoke(target, args);
}
#endif
