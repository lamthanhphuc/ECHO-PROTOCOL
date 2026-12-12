using System;
using System.IO;
using System.Reflection;
using EchoProtocol.AI.Common.AED;
using NUnit.Framework;
using UnityEngine;

namespace EchoProtocol.Networking.Tests
{
    public sealed class AEDV02HostGuardTests
    {
        [Test]
        public void ReleaseGodModeRoutesToStateAuthorityAndRespectsTheTestMatchPolicy()
        {
            var source = File.ReadAllText("Assets/_Project/Scripts/Networking/Player/NetworkPlayerLifeState.cs");
            StringAssert.IsMatch(@"RpcRequestDebugGodModeToggle\(\);\s*\}\s*\[Rpc\(RpcSources.InputAuthority, RpcTargets.StateAuthority\)\]", source);
            int toggle = source.IndexOf("private void ToggleDebugGodModeAuthoritative", StringComparison.Ordinal);
            int guard = source.IndexOf("#if !UNITY_EDITOR && !DEVELOPMENT_BUILD", toggle, StringComparison.Ordinal);
            Assert.That(guard, Is.GreaterThanOrEqualTo(0));
            var release = source.Substring(guard, source.IndexOf("#endif", guard, StringComparison.Ordinal) - guard);
            StringAssert.Contains("CanUseReleaseMatchCheats != true", release);
            StringAssert.Contains("!authority.V02GodModeAllowed", release);
            StringAssert.Contains("balance.IsTestOnly", release);
            StringAssert.Contains("return;", release);
        }

        [Test]
        public void ReleaseCheatsRequireDemoBuildAndAuthenticatedActiveGameplay()
        {
            const string networking = "Assets/_Project/Scripts/Networking/";
            var runtime = File.ReadAllText(networking + "Authority/MatchAuthorityRuntime.cs");
            int start = runtime.IndexOf("internal bool CanUseReleaseMatchCheats", StringComparison.Ordinal);
            Assert.That(start, Is.GreaterThanOrEqualTo(0));
            var release = runtime.Substring(start, runtime.IndexOf("#endif", start, StringComparison.Ordinal) - start);
            StringAssert.Contains("#if ECHO_DEMO_RELEASE", runtime.Substring(0, start));
            var branches = release.Split(new[] { "#else" }, StringSplitOptions.None);
            Assert.That(branches.Length, Is.EqualTo(2));
            StringAssert.Contains("HasStateAuthority && CanRequestReleaseMatchCheats", branches[0]);
            StringAssert.Contains("!AuthSession.IsAuthenticated", branches[0]);
            StringAssert.Contains("match.Status == NetworkMatchStatus.Running && match.IsGameplayReleased", branches[0]);
            StringAssert.Contains("run.CanOpenDemoCommands && !run.IsFinished && !run.IsOpeningBlocked", branches[0]);
            StringAssert.DoesNotContain("IsTestOnly", branches[0]);
            StringAssert.Contains("CanUseReleaseMatchCheats => false;", branches[1]);
            StringAssert.Contains("CanRequestReleaseMatchCheats => false;", branches[1]);
            var life = File.ReadAllText(networking + "Player/NetworkPlayerLifeState.cs");
            StringAssert.IsMatch(
                @"SetDebugTeamToolAuthoritative\(\s*int toolId\)\s*\{\s*#if !UNITY_EDITOR && !DEVELOPMENT_BUILD\s*if \(MatchAuthorityRuntime.Instance\?\.CanUseReleaseMatchCheats != true\) return;",
                life);
            var match = File.ReadAllText(networking + "Match/NetworkMatchState.cs");
            foreach (var zone in new[] { 2, 3 })
                StringAssert.IsMatch(
                    @"bool DebugSkipToZone" + zone + @"\(PlayerRef actor\)\s*\{\s*#if !UNITY_EDITOR && !DEVELOPMENT_BUILD\s*if \(MatchAuthorityRuntime.Instance\?\.CanUseReleaseMatchCheats != true\) return false;",
                    match);
        }

        [TestCase(true, true, false)]
        [TestCase(true, false, true)]
        [TestCase(false, true, false)]
        [TestCase(false, false, false)]
        public void V02_GodModeWithNormalToolsRejectsDebugInventoryOverride(bool godMode, bool normalTools, bool expected)
        {
            var life = Type.GetType("EchoProtocol.Networking.NetworkPlayerLifeState, Assembly-CSharp", true);
            var guard = life.GetMethod("CanOverrideDebugTeamTool", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(guard, Is.Not.Null);
            Assert.That(guard.Invoke(null, new object[] { godMode, normalTools }), Is.EqualTo(expected));
        }

        [TestCase(true, true, true, true)]
        [TestCase(true, true, false, false)]
        [TestCase(false, true, true, false)]
        [TestCase(false, true, false, false)]
        [TestCase(false, false, true, true)]
        [TestCase(false, false, false, false)]
        public void V02_LockedAdaptiveStartPreservesModeInDevelopment(
            bool lockedBalance, bool development, bool adaptive, bool expected)
        {
            var runtime = Type.GetType("EchoProtocol.Networking.Authority.MatchAuthorityRuntime, Assembly-CSharp", true);
            var guard = runtime.GetMethod("UseAdaptiveStart", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(guard, Is.Not.Null);
            var mode = Enum.Parse(guard.GetParameters()[2].ParameterType, adaptive ? "Adaptive" : "Fixed");
            Assert.That(guard.Invoke(null, new[] { (object)lockedBalance, development, mode }), Is.EqualTo(expected));
            if (lockedBalance && development && adaptive)
            {
                var lobby = Type.GetType("EchoProtocol.Networking.LobbyManager, Assembly-CSharp", true);
                var prepare = lobby.GetMethod("RequiresAutomaticBalance", BindingFlags.Static | BindingFlags.NonPublic);
                Assert.That(prepare.Invoke(null, new[] { (object)development, false, mode }), Is.True,
                    "Adaptive QA must use the same mode at preparation and start.");
            }
        }

        [TestCase(true, false, true, true)]
        [TestCase(true, false, false, false)]
        [TestCase(false, false, true, true)]
        [TestCase(false, false, false, true)]
        [TestCase(true, true, true, false)]
        [TestCase(false, true, true, false)]
        public void V02_AdaptiveDevelopmentPinsBackendPolicyBeforeStart(
            bool development, bool salvage, bool adaptive, bool expected)
        {
            var lobby = Type.GetType("EchoProtocol.Networking.LobbyManager, Assembly-CSharp", true);
            var guard = lobby.GetMethod("RequiresAutomaticBalance", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(guard, Is.Not.Null);
            var modeType = guard.GetParameters()[2].ParameterType;
            var mode = Enum.Parse(modeType, adaptive ? "Adaptive" : "Fixed");
            Assert.That(guard.Invoke(null, new[] { (object)development, salvage, mode }), Is.EqualTo(expected));
        }

        [Test]
        public void V02_AsyncSourceResponseRejectsExcludedAndSupersededCapture()
        {
            var runtime = Type.GetType("EchoProtocol.Networking.Authority.MatchAuthorityRuntime, Assembly-CSharp", true);
            var guard = runtime.GetMethod("V02SourceResponseMatches", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(guard, Is.Not.Null);
            var match = Guid.NewGuid();
            object[] args = { match, match, "1:2:roster", "1:2:roster", 4, 4, "NONE" };
            Assert.That(guard.Invoke(null, args), Is.True);
            args[6] = "SOURCE_INCOMPLETE";
            Assert.That(guard.Invoke(null, args), Is.False);
            args[6] = "INVENTORY_LINEAGE_INVALID";
            Assert.That(guard.Invoke(null, args), Is.False);
            args[6] = "DEBUG_GAMEPLAY";
            Assert.That(guard.Invoke(null, args), Is.False);
            args[6] = "NONE"; args[5] = 3;
            Assert.That(guard.Invoke(null, args), Is.False);
            args[5] = 4; args[3] = "1:3:roster";
            Assert.That(guard.Invoke(null, args), Is.False);
            args[3] = "1:2:roster"; args[1] = Guid.NewGuid();
            Assert.That(guard.Invoke(null, args), Is.False);
        }
        [Test]
        public void V02_NativeSceneLoadUsesPilotOnlyConnectionTimeout()
        {
            var source = File.ReadAllText("Assets/_Project/Scripts/Networking/Authority/AEDV02NativeHarness.cs");
            StringAssert.Contains("#if AED_V02_PILOT_HARNESS", source);
            StringAssert.Contains("Fusion.NetworkProjectConfig.Global.Network.ConnectionTimeout = 90f", source);
        }

        private static Type Authority => Type.GetType("EchoProtocol.AI.AED.AEDv2Authority, Assembly-CSharp", true);
        private readonly Guid _match = Guid.NewGuid();
        private readonly DateTime _now = new DateTime(2026, 10, 14, 12, 0, 0, DateTimeKind.Utc);
        private readonly string _roster = AEDV02Plan.Hash("ROSTER");
        [SetUp] public void Reset() => Authority.GetMethod("Reset").Invoke(null, new object[] { Guid.Empty });
        [TearDown] public void Cleanup() => Reset();

        [Test]
        public void V02_ApprovedHostPlan_IsConsumedByStalkerAndReplayDoesNotIncrementRevision()
        {
            var initial = Payload(AEDV02Plan.Normal(), 0);
            Assert.That(Commit(initial, true, true, true, true), Is.True);
            Assert.That(Commit(initial, true, true, true, true), Is.True);
            var relief = AEDV02Plan.Normal().With(AEDV02Key.ChaseSpeed, 7);
            var changed = Payload(relief, 1);
            Assert.That(Commit(changed, true, true, true, true), Is.True);
            var get = new object[] { _match, null, 0 };
            Assert.That(Authority.GetMethod("TryGetV02").Invoke(null, get), Is.EqualTo(true));
            Assert.That(get[2], Is.EqualTo(2));
            var bridge = Type.GetType("EchoProtocol.AI.AED.AEDv2GameplayBridge, Assembly-CSharp", true);
            var profile = bridge.GetMethod("ToV02NormalDifficultyProfile").Invoke(null, new[] { get[1] });
            var gameObject = new GameObject("V02ConsumerTest");
            try
            {
                var controller = gameObject.AddComponent(Type.GetType("EchoProtocol.AI.Stalker.StalkerController, Assembly-CSharp", true));
                controller.GetType().GetMethod("SetAEDv2ProfileOwnership").Invoke(controller, new object[] { true });
                controller.GetType().GetMethod("ApplyMatchDifficulty").Invoke(controller, new[] { profile });
                Assert.That(controller.GetType().GetProperty("AppliedChaseSpeed").GetValue(controller), Is.EqualTo(7));
                var agent = gameObject.GetComponent<UnityEngine.AI.NavMeshAgent>();
                Assert.That(agent, Is.Not.Null);
                var stateField = controller.GetType().GetField("currentState", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(stateField, Is.Not.Null);
                stateField.SetValue(controller, Enum.Parse(stateField.FieldType, "CHASE"));
                controller.GetType().GetMethod("ApplyMovementSpeedForCurrentState", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(controller, null);
                Assert.That(agent.speed, Is.EqualTo(7f), "Approved chase speed must reach the actual navigation consumer.");
                Assert.That(controller.GetType().GetProperty("AppliedSearchDuration").GetValue(controller), Is.EqualTo(2.25));
            }
            finally { UnityEngine.Object.DestroyImmediate(gameObject); }
        }

        [TestCase("client")]
        [TestCase("fixed")]
        [TestCase("toggle")]
        [TestCase("mode")]
        [TestCase("difficulty")]
        [TestCase("snapshot")]
        [TestCase("roster")]
        [TestCase("match")]
        [TestCase("expired")]
        [TestCase("fingerprint")]
        [TestCase("policy")]
        [TestCase("window")]
        [TestCase("approval")]
        [TestCase("revision")]
        [TestCase("unsafe")]
        [TestCase("missing-source")]
        public void V02_HostGuardFailsClosed(string failure)
        {
            Assert.That(Commit(Payload(AEDV02Plan.Normal(), 0), true, true, true, true), Is.True);
            var data = Payload(AEDV02Plan.Normal().With(AEDV02Key.ChaseSpeed, 7), 1);
            switch (failure)
            {
                case "mode": Set(data.Request, "resolutionMode", "Fixed"); break;
                case "difficulty": Set(data.Request, "difficulty", "Hard"); break;
                case "snapshot": Set(data.Approval, "snapshotFingerprint", AEDV02Plan.Hash("wrong")); break;
                case "roster": Set(data.Approval, "rosterIdentity", AEDV02Plan.Hash("wrong")); break;
                case "match": Set(data.Approval, "matchId", Guid.NewGuid().ToString("D")); break;
                case "expired": Set(data.Approval, "expiresAtUtc", _now.AddSeconds(-1).ToString("O")); break;
                case "fingerprint": Set(data.Approval, "planFingerprint", AEDV02Plan.Hash("wrong")); break;
                case "policy": Set(data.Request, "policyVersion", "WRONG"); break;
                case "window": Set(data.Approval, "windowId", AEDV02Plan.Hash("wrong")); break;
                case "approval": Set(data.Approval, "approvalStatus", "HOLD"); break;
                case "revision": Set(data.Approval, "expectedPlanRevision", 0); break;
                case "missing-source": Set(data.Request, "sourceFingerprint", ""); Set(data.Approval, "sourceFingerprint", ""); break;
            }
            Assert.That(Commit(data, failure != "client", failure != "fixed", failure != "toggle", failure != "unsafe"), Is.False);
            var read = new object[] { _match, null, 0 };
            Authority.GetMethod("TryGetV02").Invoke(null, read);
            Assert.That(read[2], Is.EqualTo(1));
            Assert.That(((AEDV02Plan)read[1]).Fingerprint(), Is.EqualTo(AEDV02Plan.Normal().Fingerprint()));
        }

        [Test]
        public void V02_NormalProfileUsesApprovedMinionCapsAndPreservesOtherFixedParameters()
        {
            var bridge = Type.GetType("EchoProtocol.AI.AED.AEDv2GameplayBridge, Assembly-CSharp", true);
            var profile = bridge.GetMethod("ToV02NormalDifficultyProfile").Invoke(null, new object[] { AEDV02Plan.Normal() });
            var difficulty = Type.GetType("EchoProtocol.Gameplay.MatchDifficulty, Assembly-CSharp", true);
            var normal = Type.GetType("EchoProtocol.Gameplay.MatchDifficultyProfiles, Assembly-CSharp", true).GetMethod("Get")
                .Invoke(null, new[] { Enum.Parse(difficulty, "Normal") });
            foreach (var property in profile.GetType().GetProperties())
            {
                object expected = property.Name switch
                {
                    "Zone1MinionCap" => (int)AEDV02Plan.Normal().Get(AEDV02Key.Zone1MinionCap),
                    "Zone2MinionCap" => (int)AEDV02Plan.Normal().Get(AEDV02Key.Zone2MinionCap),
                    "Zone3MinionCap" => (int)AEDV02Plan.Normal().Get(AEDV02Key.Zone3AdaptiveMinionCap),
                    _ => property.GetValue(normal)
                };
                Assert.That(property.GetValue(profile), Is.EqualTo(expected), property.Name);
            }
        }

        [TestCase(0, 1, false)]
        [TestCase(1, 1, true)]
        [TestCase(1, 2, true)]
        [TestCase(1, 3, false)]
        [TestCase(1, 4, false)]
        public void V02_PilotCabinetPermissionReservesOnlyTheTwoApprovedZones(int enabled, int zone, bool reserved)
        {
            var plan = AEDV02Plan.Normal().With(AEDV02Key.CabinetAmbushEnabled, enabled);
            Assert.That(plan.ReservesCabinetBudget(zone), Is.EqualTo(reserved));
            Assert.That(plan.PositiveTokens(0), Is.Zero); // Permission is not a fabricated active encounter.
            Assert.That(plan.Get(AEDV02Key.DetectionAcquireSeconds), Is.EqualTo(1.25));
        }

        [TestCase("independent-relief", true)]
        [TestCase("unsafe-source", false)]
        [TestCase("relevant-cause-with-other-gap", true)]
        [TestCase("other-evidence-missing", false)]
        [TestCase("resource-action", false)]
        [TestCase("adverse-action", false)]
        [TestCase("competing-actions", true)]
        [TestCase("partial-score-relief", true)]
        [TestCase("invalid-pressure-value", false)]
        public void V02_HostEligibilityScopesUnknownResourceAccess(string scenario, bool proposed)
        {
            Assert.That(Commit(Payload(AEDV02Plan.Normal(), 0), true, true, true, true), Is.True);
            var source = Source(scenario);
            var gameObject = new GameObject("V02EligibilityTest");
            try
            {
                var runtimeType = Type.GetType("EchoProtocol.Networking.Authority.MatchAuthorityRuntime, Assembly-CSharp", true);
                var runtime = gameObject.AddComponent(runtimeType);
                runtimeType.GetField("<MatchId>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(runtime, _match);
                runtimeType.GetField("<LastVerifiedV02Source>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(runtime, source);
                var method = runtimeType.GetMethod("TryProposeV02", BindingFlags.Instance | BindingFlags.NonPublic);
                var args = new object[] { null, 0, null, null, 0, null };

                Assert.That(method.Invoke(runtime, args), Is.EqualTo(proposed), scenario);
                if (proposed)
                {
                    var next = (AEDV02Plan)args[3];
                    Assert.That(next.Fingerprint(), Is.Not.EqualTo(AEDV02Plan.Normal().Fingerprint()));
                    Assert.That(next.Get(AEDV02Key.ResourceGrade), Is.EqualTo(AEDV02Plan.Normal().Get(AEDV02Key.ResourceGrade)));
                    Assert.That(next.Get(AEDV02Key.OptionalToolBudget), Is.EqualTo(AEDV02Plan.Normal().Get(AEDV02Key.OptionalToolBudget)));
                    if (scenario == "competing-actions") Assert.That(ChangedKey(next), Is.EqualTo(AEDV02Key.Zone1MinionCap));
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(gameObject); }
        }

        [Test]
        public void V02_ResourceGradeEmergencyEvidenceIsRequiredOnlyForGradeThree()
        {
            var runtimeType = Type.GetType("EchoProtocol.Networking.Authority.MatchAuthorityRuntime, Assembly-CSharp", true);
            var gate = runtimeType.GetMethod("ResourceGradeEmergencySatisfied", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(gate, Is.Not.Null);
            var source = Source("independent-relief");
            var player = ((Array)source.GetType().GetField("players").GetValue(source)).GetValue(0);
            Set(player, "score", .2d);
            Assert.That(gate.Invoke(null, new[] { (object)1, source }), Is.EqualTo(true));
            Assert.That(gate.Invoke(null, new[] { (object)2, source }), Is.EqualTo(true));
            Assert.That(gate.Invoke(null, new[] { (object)3, source }), Is.EqualTo(false));
            Set(player, "score", .85d);
            Assert.That(gate.Invoke(null, new[] { (object)3, source }), Is.EqualTo(true));
        }

        [Test]
        public void V02_SupportSourceUsesConfiguredEvidenceAge()
        {
            var runtimeType = Type.GetType("EchoProtocol.Networking.Authority.MatchAuthorityRuntime, Assembly-CSharp", true);
            var configType = Type.GetType("EchoProtocol.AI.AED.AEDV02ConfigurationDto, Assembly-CSharp", true);
            var gameObject = new GameObject("V02 support age test");
            try
            {
                var runtime = gameObject.AddComponent(runtimeType);
                var config = Activator.CreateInstance(configType);
                Set(config, "evidenceMaxAgeSeconds", 5d);
                runtimeType.GetField("_v02Configuration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(runtime, config);
                var fresh = runtimeType.GetMethod("V02SourceWithinAge", BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(fresh, Is.Not.Null);
                Assert.That(fresh.Invoke(runtime, new object[] { _now.AddSeconds(-4).ToString("O"), _now }), Is.EqualTo(true));
                Assert.That(fresh.Invoke(runtime, new object[] { _now.AddSeconds(-6).ToString("O"), _now }), Is.EqualTo(false));
                runtimeType.GetField("_v02Configuration", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(runtime, null);
                Assert.That(fresh.Invoke(runtime, new object[] { _now.AddSeconds(-6).ToString("O"), _now }), Is.EqualTo(true));
            }
            finally { UnityEngine.Object.DestroyImmediate(gameObject); }
        }

        [Test]
        public void V02_IncompletePressureCannotPopulateRuntimeTierCache()
        {
            Assert.That(Commit(Payload(AEDV02Plan.Normal(), 0), true, true, true, true), Is.True);
            var source = Source("independent-relief");
            var accepted = Authority.GetMethod("AcceptV02Source");
            var sourcePlayers = (Array)source.GetType().GetField("players").GetValue(source);
            var playerUserId = Guid.Parse((string)sourcePlayers.GetValue(0).GetType().GetField("userId").GetValue(sourcePlayers.GetValue(0)));
            Assert.That(accepted.Invoke(null, new object[] { _match, source, _roster, new[] { playerUserId }, _now }), Is.EqualTo(false));
            var pressure = new object[] { _match, playerUserId, _now, null };
            Assert.That(Authority.GetMethod("TryGetV02Pressure").Invoke(null, pressure), Is.EqualTo(false));
            Assert.That(Authority.GetMethod("V02StableTier").Invoke(null,
                new object[] { _match, playerUserId, _now, 100d }), Is.EqualTo(-1));
        }

        [TestCase(0L, 120L, 10, true)]
        [TestCase(0L, 121L, 10, false)]
        [TestCase(10L, 9L, 10, false)]
        [TestCase(0L, 1L, 0, false)]
        public void V02_CabinetReservationTtlUsesMonotonicTicks(long clueTick, long nowTick, int tickRate, bool fresh)
        {
            var runtime = Type.GetType("EchoProtocol.AI.Stalker.Networking.StalkerFusionRuntime, Assembly-CSharp", true);
            Assert.That(runtime.GetMethod("IsCabinetReservationFresh", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { clueTick, nowTick, tickRate }), Is.EqualTo(fresh));
        }

        private object Source(string scenario)
        {
            var source = Activator.CreateInstance(Type.GetType("EchoProtocol.AI.AED.AEDV02SourceResultDto, Assembly-CSharp", true));
            var playerType = Type.GetType("EchoProtocol.AI.AED.AEDV02PlayerPressureDto, Assembly-CSharp", true);
            var player = Activator.CreateInstance(playerType);
            double[] components = scenario switch
            {
                "independent-relief" or "unsafe-source" or "relevant-cause-with-other-gap" => new[] { 1d, 0d, 0d, 0d, 0d },
                "partial-score-relief" => new[] { .8d, 0d, 0d, 0d, 0d },
                "competing-actions" => new[] { .3d, .8d, 0d, 0d, 0d },
                "resource-action" => new[] { 0d, 0d, 0d, 1d, 0d },
                _ => new double[5]
            };
            Set(player, "components", components);
            Set(player, "score", scenario == "partial-score-relief" ? .8d : scenario == "invalid-pressure-value" ? double.NaN : .2d);
            var user = Guid.NewGuid().ToString("D"); Set(player, "userId", user);
            var players = Array.CreateInstance(playerType, 1); players.SetValue(player, 0);
            Set(source, "players", players);
            Set(source, "phaseOrdinal", 1); Set(source, "startTick", 0L); Set(source, "endTick", 1800L);
            Set(source, "zone", scenario == "competing-actions" ? 1 : 0);
            Set(source, "rosterIdentity", string.Empty); Set(source, "planRevision", 1);
            Set(source, "planFingerprint", AEDV02Plan.Normal().Fingerprint());
            Set(source, "sourceEndedAtUtc", DateTime.UtcNow.ToString("O"));
            Set(source, "safeWindow", scenario != "unsafe-source");
            Set(source, "pressureComplete", false); Set(source, "opportunityContractVersion", AEDV02PilotOpportunities.Version);
            Set(source, "missingChannels", scenario is "other-evidence-missing" or "relevant-cause-with-other-gap"
                ? new[] { "ResourceAccess", "MinionDeaths" } : new[] { "ResourceAccess" });
            if (scenario == "resource-action")
            {
                var needType = Type.GetType("EchoProtocol.AI.AED.AEDV02ResourceNeedDto, Assembly-CSharp", true);
                var need = Activator.CreateInstance(needType);
                var needs = Array.CreateInstance(needType, 1); needs.SetValue(need, 0);
                Set(source, "resourceNeeds", needs);
            }
            if (scenario == "adverse-action")
            {
                Set(source, "increaseAxes", new[] { "Minion" });
                Set(source, "teamPressureStatus", "Verified"); Set(source, "teamPressureTier", 3);
            }
            if (scenario is "independent-relief" or "unsafe-source" or "relevant-cause-with-other-gap" or "competing-actions" or "resource-action")
            {
                var opportunityType = Type.GetType("EchoProtocol.AI.AED.AEDV02ResolvedOpportunityDto, Assembly-CSharp", true);
                var opportunities = Array.CreateInstance(opportunityType, scenario == "competing-actions" ? 2 : 1);
                var axes = scenario == "competing-actions" ? new[] { "Stalker", "Minion" } :
                    new[] { scenario == "resource-action" ? "ResourceManagement" : "Stalker" };
                for (int i = 0; i < axes.Length; i++)
                {
                    var opportunity = Activator.CreateInstance(opportunityType);
                    Set(opportunity, "id", axes[i] + ":episode-1"); Set(opportunity, "userId", user);
                    Set(opportunity, "axis", axes[i]); Set(opportunity, "resolution", "Failure");
                    Set(opportunity, "startTick", 1L); Set(opportunity, "endTick", 2L);
                    opportunities.SetValue(opportunity, i);
                }
                Set(source, "resolvedOpportunities", opportunities);
            }
            return source;
        }

        private static AEDV02Key ChangedKey(AEDV02Plan next)
        {
            var normal = AEDV02Plan.Normal().ToArray(); var values = next.ToArray();
            for (int i = 0; i < values.Length; i++) if (values[i] != normal[i]) return (AEDV02Key)i;
            return default;
        }

        private bool Commit((object Request, object Approval) data, bool host, bool adaptiveNormal, bool enabled, bool safe) =>
            (bool)Authority.GetMethod("CommitV02").Invoke(null, new object[] { _match, data.Request, data.Approval, _roster, host, adaptiveNormal, enabled, safe, _now, null, null });
        private (object Request, object Approval) Payload(AEDV02Plan plan, int previousRevision)
        {
            var request = Activator.CreateInstance(Type.GetType("EchoProtocol.AI.AED.AEDV02DecisionRequestDto, Assembly-CSharp", true));
            var approval = Activator.CreateInstance(Type.GetType("EchoProtocol.AI.AED.AEDV02DecisionResultDto, Assembly-CSharp", true));
            var point = previousRevision == 0 ? AEDV02DecisionPoint.PRE_MATCH : AEDV02DecisionPoint.SAFE_WINDOW;
            var source = previousRevision == 0 ? "" : AEDV02Plan.Hash("source");
            int ordinal = previousRevision == 0 ? 0 : 1, sequence = previousRevision == 0 ? 0 : 1;
            string decision = Guid.NewGuid().ToString("D"), snapshot = Guid.NewGuid().ToString("D"), scene = AEDV02Plan.Hash("scene");
            foreach (var target in new[] { request, approval })
            {
                Set(target, "decisionId", decision); Set(target, "phaseOrdinal", ordinal); Set(target, "decisionPoint", point.ToString());
                Set(target, "windowSequence", sequence); Set(target, "windowId", AEDV02Plan.WindowId(_match, ordinal, point, sequence, 0, 1800, source));
                Set(target, "expectedPlanRevision", previousRevision); Set(target, "previousPlanFingerprint", AEDV02Plan.Normal().Fingerprint());
                Set(target, "planValues", plan.ToArray()); Set(target, "snapshotId", snapshot); Set(target, "snapshotFingerprint", AEDV02Plan.Hash("snapshot"));
                Set(target, "rosterIdentity", _roster); Set(target, "sourceFingerprint", source); Set(target, "sceneManifestFingerprint", scene);
                Set(target, "policyVersion", AEDV02PilotPolicy.Version); Set(target, "catalogVersion", AEDV02Plan.CatalogVersion); Set(target, "targetPhaseName", "CORE_COLLECTION");
            }
            Set(request, "resolutionMode", "Adaptive"); Set(request, "difficulty", "Normal"); Set(request, "startTick", 0L); Set(request, "endTick", 1800L);
            Set(approval, "matchId", _match.ToString("D")); Set(approval, "planRevision", previousRevision + 1); Set(approval, "planFingerprint", plan.Fingerprint());
            Set(approval, "approvalStatus", "APPROVED"); Set(approval, "applyStatus", "PENDING"); Set(approval, "expiresAtUtc", _now.AddSeconds(10).ToString("O"));
            return (request, approval);
        }
        private static void Set(object target, string field, object value) => target.GetType().GetField(field).SetValue(target, value);
    }
}
