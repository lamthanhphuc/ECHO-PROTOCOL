using System;
using System.Collections;
using System.Reflection;
using EchoProtocol.AI.Listener.Noise;
using EchoProtocol.MatchFlow;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Loading;
using EchoProtocol.Tools.Scanner;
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
    private NetworkPlayerInput nextInput;

    public IEnumerator FacilityBackwardSprintUsesWalkWhileForwardSpendsStamina()
    {
        yield return StartFacility();
        var movement = player.GetComponent<NetworkPlayerMovement>();
        var controller = player.GetComponent<NetworkCharacterController>();
        var position = player.transform.position;
        var startStamina = movement.CurrentStamina;
        Assert.That(startStamina, Is.GreaterThan(5f));

        var lastNoise = typeof(NetworkPlayerMovement).GetField("_lastMovementNoiseType", Members);
        Assert.That(lastNoise, Is.Not.Null);
        nextInput = new NetworkPlayerInput { Move = Vector2.down, SprintHeld = true };
        yield return WaitUntil(() => movement.AnimationMoveInput.y < 0f
            && player.transform.position.z < position.z - .03f, "Backward input was not simulated.");
        Assert.That(movement.CurrentStamina, Is.EqualTo(startStamina).Within(.001f));
        Assert.That(lastNoise.GetValue(movement), Is.EqualTo(RuntimeNoiseType.WALK));
        Assert.That(controller.maxSpeed, Is.EqualTo(ReadSpeed(movement, "EffectiveWalkSpeed")).Within(.001f));

        nextInput.Move = Vector2.up;
        yield return WaitUntil(() => movement.AnimationMoveInput.y > 0f
            && movement.CurrentStamina < startStamina, "Forward sprint did not consume stamina.");
        Assert.That(lastNoise.GetValue(movement), Is.EqualTo(RuntimeNoiseType.SPRINT));
        Assert.That(controller.maxSpeed, Is.EqualTo(ReadSpeed(movement, "EffectiveSprintSpeed")).Within(.001f));
        Assert.That(movement.CanSprintInDirection(new Vector2(1f, -.01f)), Is.True);
        Assert.That(movement.CanSprintInDirection(new Vector2(1f, -.011f)), Is.False);
    }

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

    public IEnumerator FacilityReviveRejectsInvalidRequestsAndConsumesOneKit()
    {
        yield return StartFacility();
        // The local runner supplies the real requester. The second avatar is an
        // authority-owned target for the Host RPC and has no second input client.
        var targetObject = SpawnAvatar(player.transform.position + Vector3.right, Quaternion.identity, PlayerRef.None);
        var target = targetObject.GetComponent<NetworkPlayerLifeState>();
        var inventory = player.GetComponent<LobbyPlayerState>();
        var interactor = player.GetComponent<NetworkPlayerInteractor>();
        inventory.SetGameplayToolId(LobbyPlayerState.FirstAidKitToolId);
        Assert.That(inventory.ToolId, Is.EqualTo(LobbyPlayerState.FirstAidKitToolId));

        yield return ExpectReviveDenied(interactor, target, inventory, InteractionValidationResult.InvalidTargetState);
        Set(target, nameof(target.Status), NetworkPlayerLifeStatus.Downed);
        var maximumRevives = (int)typeof(NetworkPlayerLifeState).GetProperty("MaximumRevivesPerZone", Members).GetValue(target);
        Assert.That(maximumRevives, Is.InRange(1, 10));
        Set(target, nameof(target.ReviveCount), maximumRevives);
        yield return ExpectReviveDenied(interactor, target, inventory, InteractionValidationResult.InvalidTargetState);
        Set(target, nameof(target.ReviveCount), 0);

        var near = player.transform.position + Vector3.right;
        targetObject.GetComponent<NetworkCharacterController>().Teleport(near + Vector3.up * 30f);
        yield return ExpectReviveDenied(interactor, target, inventory, InteractionValidationResult.ReviveOutOfRange);
        targetObject.GetComponent<NetworkCharacterController>().Teleport(near);
        inventory.SetGameplayToolId(0);
        yield return ExpectReviveDenied(interactor, target, inventory, InteractionValidationResult.MedkitRequired);
        inventory.SetGameplayToolId(LobbyPlayerState.FirstAidKitToolId);

        yield return RequestRevive(interactor, target, InteractionValidationResult.Accepted);
        Assert.That(target.IsReviveInProgress, Is.True);
        Assert.That(inventory.ToolId, Is.EqualTo(LobbyPlayerState.FirstAidKitToolId));
        yield return ExpectReviveDenied(interactor, target, inventory, InteractionValidationResult.InvalidTargetState);
        yield return WaitUntil(() => target.Status == NetworkPlayerLifeStatus.Alive, "Revive did not finish.", 15f);
        Assert.That(target.ReviveCount, Is.EqualTo(1));
        Assert.That(target.MatchReviveCount, Is.EqualTo(1));
        Assert.That(inventory.ToolId, Is.Zero);
        Assert.That(inventory.TeamToolUsesRemaining, Is.Zero);
        Assert.That(interactor.FirstAidRevivesUsedThisMatch, Is.EqualTo(1));
        yield return ExpectReviveDenied(interactor, target, inventory, InteractionValidationResult.MedkitRequired);

        inventory.SetGameplayToolId(LobbyPlayerState.FirstAidKitToolId);
        Set(target, nameof(target.Status), NetworkPlayerLifeStatus.Downed);
        Set(match, nameof(match.Status), NetworkMatchStatus.Ended);
        var ended = ExitState(target);
        yield return ExpectReviveDenied(interactor, target, inventory, InteractionValidationResult.InvalidRequester);
        Assert.That(ExitState(target), Is.EqualTo(ended));
    }

    public IEnumerator FacilityConvoyRejectsPrematurePushRouteRefuelAndCharge()
    {
        yield return StartFacility();
        var zone3 = Zone3MissionDirector.Instance;
        Assert.That(zone3, Is.Not.Null);
        Assert.That(zone3.ChargeStation, Is.Not.Null);
        Assert.That(match.CurrentPhase, Is.EqualTo(NetworkMatchPhase.CoreObjective));
        MovePlayer(zone3.FrigatePosition);
        object Snapshot() => (match.CurrentPhase, match.PhaseOrdinal, match.Zone3Pusher,
            match.Zone3FuelPointsRemaining, match.Zone3ConvoyCurrentPoint, match.Zone3ConvoyTargetPoint,
            match.Zone3ConvoyRouteLocked, match.Zone3RefuelOperator, match.Zone3RefuelProgress01,
            match.Zone3ChargeOperator, match.Zone3ChargeAccumulatedSeconds, match.EndOrdinal);
        var before = Snapshot();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            match.RequestZone3Push(true);
            Assert.That(Snapshot(), Is.EqualTo(before));
            match.RequestZone3ConvoyRouteChoice(Zone3ConvoyRoutePoint.Point01);
            Assert.That(Snapshot(), Is.EqualTo(before));
            match.RequestZone3ConvoyRefuel();
            Assert.That(Snapshot(), Is.EqualTo(before));
            Assert.That(match.RequestStartZone3Charge(), Is.False);
            Assert.That(Snapshot(), Is.EqualTo(before));
        }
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

    private static void BindCollider(SerializedObject owner, string property, Collider collider)
    {
        owner.FindProperty(property).objectReferenceValue = collider;
        owner.ApplyModifiedPropertiesWithoutUndo();
    }

    public IEnumerator PurgeFurnaceRejectsMissingOrIneligibleCarriedItem()
    {
        yield return StartFacility("Assets/Scenes/Scene_B.unity");
        yield return WaitUntil(() => match.HuntReady, "Purge furnaces did not initialize.");
        var mission = AlienHuntMission.Instance;
        Assert.That(mission, Is.Not.Null);

        const int furnaceIndex = 0;
        var furnace = mission.Furnaces[furnaceIndex];
        var controller = player.GetComponent<NetworkCharacterController>();
        controller.Teleport(furnace.transform.position);
        var before = match.HuntFurnaces[furnaceIndex];
        Assert.That(before.Fuel, Is.Zero);
        Assert.That(mission.LocalHeldIndex, Is.EqualTo(-1));
        match.RequestHuntAction(-1, furnaceIndex);
        Assert.That(match.HuntFurnaces[furnaceIndex], Is.EqualTo(before));
        Assert.That(mission.LocalHeldIndex, Is.EqualTo(-1));

        int meat = Array.FindIndex(mission.Actors, actor => actor.Kind == HuntKind.Meat && mission.Read(actor.Index).Stage == 0);
        Assert.That(meat, Is.GreaterThanOrEqualTo(0));
        controller.Teleport(mission.Actors[meat].transform.position);
        match.RequestHuntAction(meat, -1);
        Assert.That(mission.LocalHeldIndex, Is.EqualTo(meat));
        controller.Teleport(furnace.transform.position);
        var held = match.HuntEntities[meat];
        match.RequestHuntAction(-1, furnaceIndex);
        Assert.That(match.HuntFurnaces[furnaceIndex], Is.EqualTo(before));
        Assert.That(match.HuntEntities[meat], Is.EqualTo(held));
        Assert.That(mission.LocalHeldIndex, Is.EqualTo(meat));
        Assert.That(match.HuntBurned, Is.Zero);
        Assert.That(match.EndOrdinal, Is.Zero);
    }

    public IEnumerator FacilityScannerRequiresOwnershipAndEnforcesCooldown()
    {
        yield return StartFacility();
        var inventory = player.GetComponent<LobbyPlayerState>();
        var scanner = player.GetComponent<NetworkFieldScanner>();
        Assert.That(scanner, Is.Not.Null);
        yield return WaitUntil(() => !PlayerInteractionControlLock.IsGameplayInputBlocked(player.gameObject),
            "Opening presentation did not release local interaction input.");
        var initialPulse = scanner.ScanPulseOrdinal;
        var initialTimer = scanner.ScanCooldownTimer;
        Assert.That(scanner.RequestScan(), Is.False);
        Assert.That((scanner.ScanPulseOrdinal, scanner.ScanCooldownTimer), Is.EqualTo((initialPulse, initialTimer)));

        inventory.SetGameplayToolId(LobbyPlayerState.FieldScannerToolId);
        Assert.That(scanner.CanUseScannerLocally(), Is.True, "Equipped active player must be eligible to scan.");
        Assert.That(scanner.RequestScan(), Is.True);
        yield return WaitUntil(() => scanner.ScanPulseOrdinal != initialPulse, "State authority did not commit the scan.");
        Assert.That(scanner.ScanPulseOrdinal, Is.EqualTo(initialPulse + 1));
        Assert.That(scanner.IsScanActive, Is.True);
        Assert.That(scanner.IsCooldownReady, Is.False);
        var activeTimer = scanner.ScanCooldownTimer;
        Assert.That(scanner.RequestScan(), Is.False);
        Assert.That((scanner.ScanPulseOrdinal, scanner.ScanCooldownTimer), Is.EqualTo((initialPulse + 1, activeTimer)));

        var cooldownOnly = TickTimer.CreateFromSeconds(runner, 1f);
        Set(scanner, nameof(scanner.ScanCooldownTimer), cooldownOnly);
        Assert.That(scanner.IsScanActive, Is.False);
        Assert.That(scanner.IsCooldownReady, Is.False);
        Assert.That(scanner.RequestScan(), Is.False);
        Assert.That((scanner.ScanPulseOrdinal, scanner.ScanCooldownTimer), Is.EqualTo((initialPulse + 1, cooldownOnly)));
        Assert.That(inventory.ToolId, Is.EqualTo(LobbyPlayerState.FieldScannerToolId));
    }

    private IEnumerator StartFacility(string scenePath = ScenePath)
    {
        yield return SceneManager.LoadSceneAsync(scenePath, LoadSceneMode.Single);
        runner = new GameObject("FacilityAuthorityTestRunner").AddComponent<NetworkRunner>();
        var sceneManager = runner.gameObject.AddComponent<NetworkSceneManagerDefault>();
        var events = runner.gameObject.AddComponent<NetworkEvents>();
        events.OnInput ??= new NetworkEvents.InputEvent();
        events.OnInput.AddListener((_, input) => input.Set(nextInput));
        runner.ProvideInput = true;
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

    private static IEnumerator ExpectReviveDenied(NetworkPlayerInteractor interactor,
        NetworkPlayerLifeState target, LobbyPlayerState inventory, InteractionValidationResult expected)
    {
        var before = (target.Status, target.TransitionOrdinal, target.ReviveCount, target.MatchReviveCount,
            target.IsReviveInProgress, inventory.ToolId, inventory.TeamToolUsesRemaining, interactor.FirstAidRevivesUsedThisMatch);
        yield return RequestRevive(interactor, target, expected);
        Assert.That((target.Status, target.TransitionOrdinal, target.ReviveCount, target.MatchReviveCount,
            target.IsReviveInProgress, inventory.ToolId, inventory.TeamToolUsesRemaining, interactor.FirstAidRevivesUsedThisMatch),
            Is.EqualTo(before));
    }

    private static IEnumerator RequestRevive(NetworkPlayerInteractor interactor, NetworkPlayerLifeState target,
        InteractionValidationResult expected)
    {
        InteractionValidationResult? result = null;
        void Observe(InteractionRequestResult response)
        {
            if (response.TargetId == target.Object.Id) result = response.Result;
        }

        NetworkPlayerInteractor.LocalRequestCompleted += Observe;
        try
        {
            Assert.That(interactor.RequestRevive(target), Is.True);
            yield return WaitUntil(() => result.HasValue, "No authoritative revive reply was received.");
            Assert.That(result, Is.EqualTo(expected));
        }
        finally
        {
            NetworkPlayerInteractor.LocalRequestCompleted -= Observe;
        }
    }

    private static IEnumerator WaitUntil(Func<bool> condition, string failure, float timeout = 3f)
    {
        float deadline = Time.realtimeSinceStartup + timeout;
        while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.That(condition(), Is.True, failure);
    }

    private static void Set(object target, string name, object value) =>
        target.GetType().GetProperty(name, Members).SetValue(target, value);

    private static float ReadSpeed(NetworkPlayerMovement movement, string name) =>
        (float)typeof(NetworkPlayerMovement).GetProperty(name, Members).GetValue(movement);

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
