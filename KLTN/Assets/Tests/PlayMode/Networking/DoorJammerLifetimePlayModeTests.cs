using System;
using System.Collections;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

public sealed class DoorJammerLifetimePlayModeTests
{
    private NetworkRunner _runner;

    [UnityTest]
    public IEnumerator AttachedAndFreeStandingJammersExpireAfterTenSeconds()
    {
        _runner = new GameObject("Door Jammer Test Runner").AddComponent<NetworkRunner>();
        var start = _runner.StartGame(new StartGameArgs { GameMode = GameMode.Single });
        while (!start.IsCompleted) yield return null;
        Assert.That(start.Result.Ok, Is.True, start.Result.ToString());

        var jammerType = Type.GetType("EchoProtocol.Networking.NetworkDoorJammer, Assembly-CSharp", true);
        var doorType = Type.GetType("EchoProtocol.Networking.NetworkSlidingDoor, Assembly-CSharp", true);
        var jammerPrefab = Resources.Load<NetworkObject>("Network/PF_DoorJammer");
        var doorPrefab = Resources.Load<NetworkObject>("Salvage/SalvageCorridorDoor");
        var door = _runner.Spawn(doorPrefab, new Vector3(20, 20, 0)).GetComponent(doorType);
        var attached = _runner.Spawn(jammerPrefab, new Vector3(20, 20, 0));
        var freeStanding = _runner.Spawn(jammerPrefab, new Vector3(25, 20, 0));
        var attachedId = attached.Id;
        var freeStandingId = freeStanding.Id;

        Assert.That(doorType.GetMethod("TryBreakAuthoritative").Invoke(door, null), Is.EqualTo(true));
        double deployed = _runner.SimulationTime;
        Assert.That(doorType.GetMethod("TryAttachJammerAuthoritative").Invoke(door, new object[] { attached.GetComponent(jammerType) }), Is.EqualTo(true));
        Assert.That(jammerType.GetMethod("InitializeFreeStandingAuthoritative").Invoke(freeStanding.GetComponent(jammerType), null), Is.EqualTo(true));
        Assert.That(doorType.GetProperty("BlocksTraversal").GetValue(door), Is.EqualTo(true));

        float deadline = Time.realtimeSinceStartup + 20f;
        while (_runner.SimulationTime - deployed < 9.5 && Time.realtimeSinceStartup < deadline) yield return null;
        Assert.That(_runner.TryFindObject(attachedId, out _), Is.True);
        Assert.That(_runner.TryFindObject(freeStandingId, out _), Is.True);
        while ((_runner.TryFindObject(attachedId, out _) || _runner.TryFindObject(freeStandingId, out _))
            && Time.realtimeSinceStartup < deadline) yield return null;

        Assert.That(_runner.TryFindObject(attachedId, out _), Is.False);
        Assert.That(_runner.TryFindObject(freeStandingId, out _), Is.False);
        Assert.That(_runner.SimulationTime - deployed, Is.InRange(9.9, 10.35));
        Assert.That(doorType.GetProperty("BlocksTraversal").GetValue(door), Is.EqualTo(false));
    }

    [UnityTearDown]
    public IEnumerator ShutDownRunner()
    {
        if (_runner == null) yield break;
        if (_runner.IsRunning)
        {
            var shutdown = _runner.Shutdown();
            while (!shutdown.IsCompleted) yield return null;
        }
        if (_runner != null) UnityEngine.Object.Destroy(_runner.gameObject);
    }
}
