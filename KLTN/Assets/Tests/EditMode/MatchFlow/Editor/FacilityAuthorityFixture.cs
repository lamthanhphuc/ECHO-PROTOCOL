using System;
using System.Collections;
using System.Reflection;
using EchoProtocol.MatchFlow;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Loading;
using Fusion;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using Assert = NUnit.Framework.Assert;
using Object = UnityEngine.Object;

// Invoked by MapGameplayPlayModeTests so the fixture can use the registered prefab assets.
public sealed class FacilityAuthorityFixture
{
    private const string ScenePath = "Assets/Scenes/SciFi.unity";
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private NetworkRunner runner;
    private NetworkMatchState match;
    private NetworkObject player;

    public IEnumerator FacilitySecurityHoldRequiresFourRelaysAndAnEligibleNearbyActor()
    {
        yield return StartFacility();
        var director = Zone2MissionDirector.Instance;
        Assert.That(director, Is.Not.Null);
        var terminal = director.SecurityTerminal;
        Assert.That(terminal, Is.Not.Null);
        MovePlayer(terminal.transform.position);
        Set(match, nameof(match.CurrentPhase), NetworkMatchPhase.Zone2Objective);
        Set(match, nameof(match.Zone2Stage), Zone2MissionStage.FindSecurityTerminal);
        Assert.That(match.RequestDiscoverSecurityTerminal(), Is.True);
        Assert.That(match.TryReportRelayOnline(RelaySlot.RelayA_1), Is.True);
        Assert.That(match.TryReportRelayOnline(RelaySlot.RelayA_2), Is.True);
        Assert.That(match.TryReportRelayOnline(RelaySlot.RelayB_1), Is.True);
        var threeRelays = SecurityState();
        Assert.That(match.RequestStartSecurityHold(), Is.False);
        Assert.That(SecurityState(), Is.EqualTo(threeRelays));

        Assert.That(match.TryReportRelayOnline(RelaySlot.RelayB_2), Is.True);
        Assert.That(match.Zone2Stage, Is.EqualTo(Zone2MissionStage.SecurityHoldReady));
        Assert.That(match.CompletedRelayCount, Is.EqualTo(4));
        var ready = SecurityState();
        MovePlayer(terminal.transform.position + Vector3.up * (terminal.MaxInteractorDistance + 100f));
        Assert.That(match.RequestStartSecurityHold(), Is.False);
        Assert.That(SecurityState(), Is.EqualTo(ready));

        MovePlayer(terminal.transform.position);
        var terminalColliders = terminal.GetComponentsInChildren<Collider>(true);
        Assert.That(Array.Exists(terminalColliders, collider => collider.enabled && collider.gameObject.activeInHierarchy), Is.True);
        var enabledStates = Array.ConvertAll(terminalColliders, collider => collider.enabled);
        try
        {
            foreach (var collider in terminalColliders) collider.enabled = false;
            Assert.That(match.RequestStartSecurityHold(), Is.False);
            Assert.That(SecurityState(), Is.EqualTo(ready));
        }
        finally
        {
            for (int i = 0; i < terminalColliders.Length; i++) terminalColliders[i].enabled = enabledStates[i];
        }
        var life = player.GetComponent<NetworkPlayerLifeState>();
        Set(life, nameof(life.Status), NetworkPlayerLifeStatus.Downed);
        Assert.That(match.RequestStartSecurityHold(), Is.False);
        Assert.That(SecurityState(), Is.EqualTo(ready));
        Set(life, nameof(life.Status), NetworkPlayerLifeStatus.Alive);

        Assert.That(match.RequestStartSecurityHold(), Is.True);
        Assert.That(match.Zone2Stage, Is.EqualTo(Zone2MissionStage.SecurityHold));
        Assert.That(match.SecurityHoldOperator, Is.EqualTo(runner.LocalPlayer));
        Assert.That(match.SecurityHoldDurationSeconds, Is.GreaterThan(0f));
        var started = SecurityState();
        Assert.That(match.RequestStartSecurityHold(), Is.True);
        Assert.That(match.SecurityHoldParticipantCount, Is.EqualTo(1));
        Assert.That(SecurityState(), Is.EqualTo(started));
    }

    public IEnumerator FacilityExitRejectsInvalidAttemptsAndEndsOnce()
    {
        yield return StartFacility();
        var director = Zone3MissionDirector.Instance;
        Assert.That(director, Is.Not.Null);
        Assert.That(director.ExitTransform, Is.Not.Null);
        var exit = director.ExitPosition;
        var life = player.GetComponent<NetworkPlayerLifeState>();

        MovePlayer(exit);
        var early = ExitState(life);
        match.RequestZone3Exit();
        Assert.That(ExitState(life), Is.EqualTo(early));

        Set(match, nameof(match.CurrentPhase), NetworkMatchPhase.FinalHunt);
        var finalHunt = ExitState(life);
        MovePlayer(exit + Vector3.up * (director.ExitInteractionDistance + 1f));
        match.RequestZone3Exit();
        Assert.That(ExitState(life), Is.EqualTo(finalHunt));

        MovePlayer(exit);
        Set(life, nameof(life.Status), NetworkPlayerLifeStatus.Downed);
        var downed = ExitState(life);
        match.RequestZone3Exit();
        Assert.That(ExitState(life), Is.EqualTo(downed));
        Set(life, nameof(life.Status), NetworkPlayerLifeStatus.Alive);
        uint priorTransition = life.TransitionOrdinal;

        match.RequestZone3Exit();
        Assert.That(life.Status, Is.EqualTo(NetworkPlayerLifeStatus.Escaped));
        Assert.That(life.TransitionOrdinal, Is.EqualTo(priorTransition + 1));
        Assert.That(match.Status, Is.EqualTo(NetworkMatchStatus.Ended));
        Assert.That(match.CurrentPhase, Is.EqualTo(NetworkMatchPhase.MatchEnded));
        Assert.That(match.Result, Is.EqualTo(NetworkMatchResult.Win));
        Assert.That(match.EndReason, Is.EqualTo(NetworkMatchEndReason.PlayerEscaped));
        Assert.That(match.FinalSurvivorCount, Is.EqualTo(1));
        Assert.That(match.EndOrdinal, Is.EqualTo(1u));

        var ended = ExitState(life);
        match.RequestZone3Exit();
        Assert.That(ExitState(life), Is.EqualTo(ended));
    }

    public IEnumerator FloodedChargeAndExitRequireLegalPhaseAndArrival()
    {
        yield return StartFacility("Assets/Scenes/Scene_A.unity");
        var map = FloodedMapMission.Instance;
        Assert.That(map, Is.Not.Null);
        Assert.That(map.ChargeTarget, Is.Not.Null);
        Assert.That(map.ExitTarget, Is.Not.Null);
        var boarding = map.ExitTarget.BoardingVolume as BoxCollider;
        Assert.That(boarding, Is.Not.Null);
        Assert.That(boarding.enabled && boarding.gameObject.activeInHierarchy, Is.True);
        var life = player.GetComponent<NetworkPlayerLifeState>();
        var chargeTarget = map.ChargeTarget;
        var charge = chargeTarget.bounds.center;
        var exit = boarding.bounds.center;
        var hull = Array.Find(map.ExitTarget.GetComponentsInChildren<MeshCollider>(), collider => !collider.convex);
        Assert.That(hull, Is.Not.Null);

        MovePlayer(charge);
        Assert.That(match.CurrentPhase, Is.EqualTo(NetworkMatchPhase.CoreObjective));
        var early = ExitState(life);
        match.RequestFloodedCharge(true);
        Assert.That(match.Zone3ChargeOperator, Is.EqualTo(PlayerRef.None));
        Assert.That(match.Zone3ChargeAccumulatedSeconds, Is.Zero);
        Assert.That(ExitState(life), Is.EqualTo(early));

        Set(match, nameof(match.CurrentPhase), NetworkMatchPhase.Zone3FindFrigate);
        chargeTarget.enabled = false;
        match.RequestFloodedCharge(true);
        Assert.That(match.Zone3ChargeOperator, Is.EqualTo(PlayerRef.None));
        chargeTarget.enabled = true;

        var serializedMission = new SerializedObject(map);
        BindCollider(serializedMission, "chargeTarget", hull);
        MovePlayer(exit);
        match.RequestFloodedCharge(true);
        Assert.That(match.Zone3ChargeOperator, Is.EqualTo(PlayerRef.None));
        BindCollider(serializedMission, "chargeTarget", chargeTarget);
        MovePlayer(charge);

        match.RequestFloodedCharge(true);
        Assert.That(match.Zone3ChargeOperator, Is.EqualTo(runner.LocalPlayer));
        Assert.That(match.Zone3ChargeDurationSeconds, Is.EqualTo(map.ChargeSeconds));
        match.RequestFloodedCharge(false);
        Assert.That(match.Zone3ChargeOperator, Is.EqualTo(PlayerRef.None));

        Set(match, nameof(match.CurrentPhase), NetworkMatchPhase.Zone3PushFrigate);
        MovePlayer(exit);
        Assert.That((bool)match.FloodedEscortArrived, Is.False);
        var awaitingEscort = ExitState(life);
        match.RequestFloodedExit();
        Assert.That(ExitState(life), Is.EqualTo(awaitingEscort));

        Set(match, nameof(match.FloodedEscortArrived), (NetworkBool)true);
        void ExpectExitDenied()
        {
            var before = ExitState(life);
            match.RequestFloodedExit();
            Assert.That(ExitState(life), Is.EqualTo(before));
        }

        MovePlayer(exit + Vector3.up * 30f);
        ExpectExitDenied();
        var top = new Vector3(exit.x, boarding.bounds.max.y, exit.z);
        MovePlayer(top + Vector3.up * 3.01f);
        Assert.That(Vector3.Distance(boarding.ClosestPoint(player.transform.position), player.transform.position),
            Is.EqualTo(3.01f).Within(.001f));
        ExpectExitDenied();

        MovePlayer(exit);
        var serializedExit = new SerializedObject(map.ExitTarget);
        BindCollider(serializedExit, "boardingVolume", null);
        ExpectExitDenied();
        BindCollider(serializedExit, "boardingVolume", hull);
        ExpectExitDenied();
        var inactive = new GameObject("Inactive boarding test volume");
        inactive.transform.SetParent(map.ExitTarget.transform, false);
        var inactiveVolume = inactive.AddComponent<BoxCollider>();
        inactive.SetActive(false);
        BindCollider(serializedExit, "boardingVolume", inactiveVolume);
        ExpectExitDenied();
        BindCollider(serializedExit, "boardingVolume", boarding);
        boarding.enabled = false;
        ExpectExitDenied();
        boarding.enabled = true;
        var boardingSize = boarding.size;
        boarding.size = Vector3.zero;
        ExpectExitDenied();
        boarding.size = boardingSize;

        Set(life, nameof(life.Status), NetworkPlayerLifeStatus.Downed);
        ExpectExitDenied();
        Set(life, nameof(life.Status), NetworkPlayerLifeStatus.Alive);
        var unowned = SpawnAvatar(exit, Quaternion.identity, PlayerRef.None);
        runner.SetPlayerObject(runner.LocalPlayer, unowned);
        ExpectExitDenied();
        runner.SetPlayerObject(runner.LocalPlayer, player);
        runner.Despawn(unowned);

        MovePlayer(top + Vector3.up * 2.99f);
        Assert.That(Vector3.Distance(boarding.ClosestPoint(player.transform.position), player.transform.position),
            Is.EqualTo(2.99f).Within(.001f));
        match.RequestFloodedExit();
        yield return WaitUntil(() => match.IsEnded, "Eligible boarding just within 3 m did not end the match.");
        Assert.That(life.Status, Is.EqualTo(NetworkPlayerLifeStatus.Escaped));
        Assert.That(match.Result, Is.EqualTo(NetworkMatchResult.Win));
        Assert.That(match.EndReason, Is.EqualTo(NetworkMatchEndReason.PlayerEscaped));
        Assert.That(match.EndOrdinal, Is.EqualTo(1u));
        ExpectExitDenied();
    }

    public IEnumerator FloodedEscortTraversesAuthoredRoute()
    {
        yield return StartFacility("Assets/Scenes/Scene_A.unity");
        var map = FloodedMapMission.Instance;
        Assert.That(map, Is.Not.Null);
        Assert.That(map.Route.Length, Is.GreaterThan(1));
        Assert.That(map.IsEscortInDock(map.Route[map.Route.Length - 1].position), Is.True);
        Set(match, nameof(match.CurrentPhase), NetworkMatchPhase.Zone3PushFrigate);

        var tick = typeof(NetworkMatchState).GetMethod("TickFloodedMission", Members);
        Assert.That(tick, Is.Not.Null);
        tick.Invoke(match, null);
        var life = player.GetComponent<NetworkPlayerLifeState>();
        Assert.That(life.CanInitiateAction, Is.True);
        MovePlayer(match.Zone3FrigatePosition);
        int ticks = 0;
        while (!match.FloodedEscortArrived && ticks++ < 30000)
        {
            if ((player.transform.position - match.Zone3FrigatePosition).sqrMagnitude > 9f)
                MovePlayer(match.Zone3FrigatePosition);
            tick.Invoke(match, null);
        }

        Assert.That(match.FloodedRouteIndex, Is.EqualTo(map.Route.Length),
            $"Escort stopped at route index {match.FloodedRouteIndex}/{map.Route.Length}, pose {match.Zone3FrigatePosition}, speed {match.FloodedEscortSpeed}.");
        Assert.That(map.IsEscortInDock(match.Zone3FrigatePosition), Is.True,
            $"Authoritative pose {match.Zone3FrigatePosition} differs from the authored dock endpoint {map.Route[map.Route.Length - 1].position}.");
        Assert.That((bool)match.FloodedEscortArrived, Is.True);
    }

    public IEnumerator FloodedEscortApproachesDockOnFusionTicks()
    {
        yield return StartFacility("Assets/Scenes/Scene_A.unity");
        var map = FloodedMapMission.Instance;
        var last = map.Route[map.Route.Length - 1].position;
        var previous = map.Route[map.Route.Length - 2].position;
        // Stand on the bank beside the bow, where an escort can walk without entering deep water.
        var bank = new Vector3(577.15f, 0f, 297.9f);
        var terrain = Terrain.activeTerrain;
        Assert.That(terrain, Is.Not.Null);
        Assert.That(terrain.gameObject.scene, Is.EqualTo(map.gameObject.scene));
        bank.y = terrain.SampleHeight(bank) + terrain.transform.position.y + .05f;
        Assert.That(FloodedWaterBoundary.TryGetWaterBounds(out var water), Is.True);
        Assert.That(bank.y, Is.GreaterThan(water.center.y));
        Assert.That(Vector2.Distance(new Vector2(bank.x, bank.z), new Vector2(last.x, last.z)),
            Is.LessThan(map.EscortRadius), "The bank beside the bow is outside escort range at the final waypoint.");

        // Being inside the dock cannot complete an unfinished route without an escort.
        var approach = Vector3.MoveTowards(last, previous, .5f);
        Assert.That(map.IsEscortInDock(approach), Is.True);
        MovePlayer(approach + Vector3.right * (map.EscortRadius + 5f));
        Assert.That(player.GetComponent<NetworkPlayerLifeState>().CanInitiateAction, Is.True);
        Set(match, nameof(match.Zone3FrigatePosition), approach);
        Set(match, nameof(match.FloodedEscortPoseReady), (NetworkBool)true);
        Set(match, nameof(match.FloodedRouteIndex), map.Route.Length - 1);
        Set(match, nameof(match.CurrentPhase), NetworkMatchPhase.Zone3PushFrigate);
        yield return new WaitForSeconds(.25f);
        Assert.That(match.Zone3FrigatePosition, Is.EqualTo(approach));
        Assert.That(match.FloodedRouteIndex, Is.EqualTo(map.Route.Length - 1));
        Assert.That((bool)match.FloodedEscortArrived, Is.False);

        // A single escort remains on dry ground for the entire final segment.
        Set(match, nameof(match.Zone3FrigatePosition), previous);
        var view = bank + Vector3.up * 1.6f;
        var towardsBow = map.ExitTarget.BoardingVolume.bounds.center - view;
        Assert.That(Physics.Raycast(view, towardsBow.normalized, out var hit, 3f, ~0,
            QueryTriggerInteraction.Collide), Is.True, "No boarding interaction is visible from the bank.");
        Assert.That(hit.collider.GetComponentInParent<FloodedEscapeInteraction>(), Is.SameAs(map.ExitTarget));
        MovePlayer(bank);
        yield return WaitUntil(() => match.FloodedEscortArrived,
            "The final approach stopped with a legal escort standing on the bank.", 10f);
        Assert.That(match.FloodedRouteIndex, Is.EqualTo(map.Route.Length));
        Assert.That(Vector3.Distance(match.Zone3FrigatePosition, last), Is.LessThanOrEqualTo(.2f));
        Assert.That(map.IsEscortInDock(match.Zone3FrigatePosition), Is.True);
        Assert.That(map.ExitTarget.CanInteract(player.gameObject), Is.True);
        map.ExitTarget.Interact(player.gameObject);
        yield return WaitUntil(() => match.IsEnded, "The eligible actor could not board from the bank.");
        Assert.That(match.EndReason, Is.EqualTo(NetworkMatchEndReason.PlayerEscaped));
        Assert.That(match.EndOrdinal, Is.EqualTo(1u));
    }

    public IEnumerator FloodedEscortCompletedAtRestUsesAuthoredDock()
    {
        yield return StartFacility("Assets/Scenes/Scene_A.unity");
        var map = FloodedMapMission.Instance;
        var last = map.Route[map.Route.Length - 1].position;
        var shoal = map.Route[map.Route.Length - 2].position;
        MovePlayer(last + Vector3.right * (map.EscortRadius + 30f));
        Assert.That(map.IsEscortInDock(shoal), Is.False);
        Assert.That(map.IsEscortInDock(last), Is.True);
        Set(match, nameof(match.FloodedEscortPoseReady), (NetworkBool)true);
        Set(match, nameof(match.FloodedRouteIndex), map.Route.Length);
        Set(match, nameof(match.Zone3FrigatePosition), shoal);
        Set(match, nameof(match.CurrentPhase), NetworkMatchPhase.Zone3PushFrigate);
        var tick = typeof(NetworkMatchState).GetMethod("TickFloodedMission", Members);
        tick.Invoke(match, null);
        Assert.That((bool)match.FloodedEscortArrived, Is.False);
        Set(match, nameof(match.Zone3FrigatePosition), last);
        tick.Invoke(match, null);
        Assert.That(match.FloodedEscortSpeed, Is.Zero);
        Assert.That((bool)match.FloodedEscortArrived, Is.True,
            "A completed route at the correct authored dock did not confirm arrival at zero speed.");
    }

    private static void BindCollider(SerializedObject owner, string property, Collider collider)
    {
        owner.FindProperty(property).objectReferenceValue = collider;
        owner.ApplyModifiedPropertiesWithoutUndo();
    }

    private IEnumerator StartFacility(string scenePath = ScenePath)
    {
        yield return SceneManager.LoadSceneAsync(scenePath, LoadSceneMode.Single);
        runner = new GameObject("FacilityAuthorityTestRunner").AddComponent<NetworkRunner>();
        var sceneManager = runner.gameObject.AddComponent<NetworkSceneManagerDefault>();
        var start = runner.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Single,
            SceneManager = sceneManager,
            Scene = SceneRef.FromIndex(SceneUtility.GetBuildIndexByScenePath(scenePath)),
            PlayerCount = 4
        });
        yield return WaitUntil(() => start.IsCompleted, "Facility runner did not start.", 25f);
        Assert.That(start.Result.Ok, Is.True);
        Assert.That(runner.LocalPlayer.IsRealPlayer, Is.True);
        var spawn = GameObject.Find("PlayerStart_EMPTY");
        Assert.That(spawn, Is.Not.Null);
        var matchPrefab = Resources.Load<NetworkObject>("Network/NetworkMatchState");
        Assert.That(matchPrefab, Is.Not.Null);
        match = runner.Spawn(matchPrefab, Vector3.zero, Quaternion.identity).GetComponent<NetworkMatchState>();
        Assert.That(match.Object.HasStateAuthority, Is.True);
        player = SpawnAvatar(spawn.transform.position, Quaternion.identity, runner.LocalPlayer);
        runner.SetPlayerObject(runner.LocalPlayer, player);
        Assert.That(player.HasInputAuthority && player.HasStateAuthority, Is.True);
        player.GetComponent<LobbyPlayerState>().MarkGameplaySpawnReadyAuthoritative();
        if (!match.IsGameplayReleased)
        {
            yield return WaitUntil(() => match.OpeningState == OpeningCutsceneState.Playing || match.IsGameplayReleased,
                "Facility opening did not start after the player registered.", 10f);
            match.RequestOpeningSkip();
            yield return WaitUntil(() => match.IsGameplayReleased, "Facility opening did not release gameplay.", 10f);
        }
    }

    private NetworkObject SpawnAvatar(Vector3 position, Quaternion rotation, PlayerRef owner)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<NetworkObject>("Assets/Prefabs/PlayerNetwork.prefab");
        Assert.That(prefab, Is.Not.Null);
        return runner.Spawn(prefab, position, rotation, owner,
            (_, obj) => obj.GetComponent<LobbyPlayerState>().InitializeAuthoritativeSelection(0, 0, true));
    }

    private void MovePlayer(Vector3 position)
    {
        player.GetComponent<NetworkCharacterController>().Teleport(position);
        Physics.SyncTransforms();
    }

    private object SecurityState() => (match.CurrentPhase, match.PhaseOrdinal, match.Zone2Stage, match.RelayCompletionMask,
        match.SecurityHoldParticipantCount, match.SecurityHoldOperator, match.SecurityHoldDurationSeconds,
        match.SecurityHoldAccumulatedSeconds, match.PowerAuthorizationCode, match.PowerAuthorizationAvailable,
        match.SecurityHoldCompleted, match.ZoneDoorsUnlocked, match.EndOrdinal);

    private object ExitState(NetworkPlayerLifeState life) => (match.CurrentPhase, match.Status, match.Result, match.EndReason,
        match.PhaseOrdinal, match.EndOrdinal, match.FinalSurvivorCount, match.LastActor, life.Status, life.TransitionOrdinal);

    private static IEnumerator WaitUntil(Func<bool> condition, string failure, float timeout = 3f)
    {
        float deadline = Time.realtimeSinceStartup + timeout;
        while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.That(condition(), Is.True, failure);
    }

    private static void Set(object target, string name, object value) =>
        target.GetType().GetProperty(name, Members).SetValue(target, value);

    public IEnumerator Cleanup()
    {
        if (runner && runner.IsRunning)
        {
            var stop = runner.Shutdown();
            while (!stop.IsCompleted) yield return null;
        }
        if (runner) Object.Destroy(runner.gameObject);
    }
}
