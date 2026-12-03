using System;
using System.Collections;
using System.Reflection;
using EchoProtocol.AI.Common.AED;
using Fusion;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace EchoProtocol.Networking.Tests
{
    public sealed class AEDV02FusionStateTests
    {
        private GameObject _runnerObject;
        private NetworkRunner _runner;

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            if (_runner != null && _runner.IsRunning)
            {
                var shutdown = _runner.Shutdown();
                while (!shutdown.IsCompleted) yield return null;
            }
            if (_runnerObject != null) UnityEngine.Object.Destroy(_runnerObject);
            Type.GetType("EchoProtocol.AI.AED.AEDv2Authority, Assembly-CSharp", true).GetMethod("Reset").Invoke(null, new object[] { Guid.Empty });
        }

        [UnityTest]
        public IEnumerator AEDV02_SingleRunner_UsesFusionStorageAndRejectsCorruptReconstruction()
        {
            _runnerObject = new GameObject("AEDV02SingleRunnerTest");
            _runner = _runnerObject.AddComponent<NetworkRunner>();
            var start = _runner.StartGame(new StartGameArgs { GameMode = GameMode.Single });
            while (!start.IsCompleted) yield return null;
            Assert.That(start.Result.Ok, Is.True, start.Result.ToString());
            var prefab = Resources.Load<GameObject>("Network/NetworkMatchState");
            Assert.That(prefab, Is.Not.Null);
            var type = Type.GetType("EchoProtocol.Networking.NetworkMatchState, Assembly-CSharp", true);
            var spawned = _runner.Spawn(prefab.GetComponent<NetworkObject>(), onBeforeSpawned: (runner, obj) =>
                type.GetField("_teamToolPickupCatalog", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(obj.GetComponent(type), null));
            Assert.That(spawned.HasStateAuthority, Is.True);
            var state = spawned.GetComponent(type);
            Assert.That(state, Is.Not.Null);
            Assert.That((bool)(NetworkBool)type.GetProperty("TeamToolWorldSpawnInitialized", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(state), Is.False);
            var match = Guid.NewGuid(); var plan = AEDV02Plan.Normal().With(AEDV02Key.ChaseSpeed, 7);
            var array = type.GetProperty("AEDV02Values", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(state);
            for (int i = 0; i < plan.ToArray().Length; i++) array.GetType().GetMethod("Set").Invoke(array, new object[] { i, plan.ToArray()[i] });
            Set(state, "AEDV02MatchId", match.ToString("D")); Set(state, "AEDV02PlanFingerprint", plan.Fingerprint()); Set(state, "AEDV02PlanRevision", 2);
            var read = new object[] { match, null, 0 };
            Assert.That(type.GetMethod("TryReadV02Plan").Invoke(state, read), Is.EqualTo(true));
            Assert.That(((AEDV02Plan)read[1]).Fingerprint(), Is.EqualTo(plan.Fingerprint()));
            Assert.That(((AEDV02Plan)read[1]).Get(AEDV02Key.ChaseSpeed), Is.EqualTo(7));
            Assert.That(read[2], Is.EqualTo(2));
            Set(state, "AEDV02PlanFingerprint", AEDV02Plan.Hash("corrupt"));
            Assert.That(type.GetMethod("TryReadV02Plan").Invoke(state, new object[] { match, null, 0 }), Is.EqualTo(false));
            Set(state, "AEDV02PlanFingerprint", plan.Fingerprint());
            Assert.That(type.GetMethod("TryReadV02Plan").Invoke(state, new object[] { Guid.NewGuid(), null, 0 }), Is.EqualTo(false));

            const BindingFlags internalMethod = BindingFlags.Instance | BindingFlags.NonPublic;
            const string history = "rev 2  Detect time (s): 1.25 -> 1.38  [receipt verified]";
            var readHud = type.GetMethod("TryReadV02Hud", internalMethod);
            type.GetMethod("SetV02HudChanges", internalMethod).Invoke(state, new object[] { match, history });
            type.GetMethod("PublishV02HudStatus", internalMethod).Invoke(state, new object[] { match, "APPROVED_REV02_PILOT" });
            var hud = new object[] { match, null, null, null };
            Assert.That(readHud.Invoke(state, hud), Is.True);
            Assert.That(hud[1], Is.EqualTo(history));
            Assert.That(hud[2], Is.EqualTo("APPROVED_REV02_PILOT"));
            Assert.That(hud[3], Is.Not.Empty);
            Assert.That(readHud.Invoke(state, new object[] { Guid.NewGuid(), null, null, null }), Is.False);

            var historyProperty = type.GetProperty("RecentMedkitSpawnMarkers", internalMethod);
            var medkitHistory = (NetworkArray<int>)historyProperty.GetValue(state);
            var supply = Type.GetType("EchoProtocol.TeamTools.TeamToolWorldSpawn, Assembly-CSharp", true);
            const BindingFlags supplyMethod = BindingFlags.Static | BindingFlags.NonPublic;
            var remember = supply.GetMethod("RememberMedkitSpawn", supplyMethod);
            var recency = supply.GetMethod("MedkitSpawnRecency", supplyMethod);
            int zoneSize = medkitHistory.Length / 3;
            remember.Invoke(null, new object[] { medkitHistory, 0, zoneSize, 42 });
            remember.Invoke(null, new object[] { medkitHistory, 0, zoneSize, 43 });
            remember.Invoke(null, new object[] { medkitHistory, 0, zoneSize, 42 });
            Assert.That(recency.Invoke(null, new object[] { medkitHistory, 0, zoneSize, 42 }), Is.EqualTo(zoneSize));
            Assert.That(recency.Invoke(null, new object[] { medkitHistory, 0, zoneSize, 43 }), Is.EqualTo(zoneSize - 1));
            Assert.That(recency.Invoke(null, new object[] { medkitHistory, 0, zoneSize, 44 }), Is.EqualTo(0));
            Assert.That(medkitHistory.Get(2), Is.Zero);
            Assert.That(recency.Invoke(null, new object[] { medkitHistory, zoneSize, zoneSize, 42 }), Is.EqualTo(0));

            type.GetMethod("ResetV02ReplicatedState", internalMethod).Invoke(state, null);
            Assert.That(recency.Invoke(null, new object[] { medkitHistory, 0, zoneSize, 42 }), Is.EqualTo(0));
            var nextMatch = Guid.NewGuid();
            Set(state, "AEDV02MatchId", nextMatch.ToString("D"));
            Set(state, "AEDV02PlanRevision", 1);
            hud[0] = nextMatch;
            Assert.That(readHud.Invoke(state, hud), Is.True);
            Assert.That(hud[1], Is.Empty);
            Assert.That(hud[2], Is.Empty);
            Assert.That(hud[3], Is.Empty);

            _runner.Despawn(spawned);
        }

        private static void Set(Component state, string name, object value)
        {
            var property = state.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
            if (property.PropertyType != value.GetType())
            {
                value = property.PropertyType.GetMethod("op_Implicit", new[] { typeof(string) }).Invoke(null, new[] { value });
            }
            property.SetValue(state, value);
        }
    }
}
