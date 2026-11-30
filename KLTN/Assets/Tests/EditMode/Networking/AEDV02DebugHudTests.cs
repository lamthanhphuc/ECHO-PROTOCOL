using System;
using System.IO;
using System.Reflection;
using EchoProtocol.AI.Common.AED;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EchoProtocol.Networking.Tests
{
    public sealed class AEDV02DebugHudTests
    {
        private static UnityEditor.TestTools.TestRunner.Api.TestRunnerApi _resultApi;
        private static UnityEditor.TestTools.TestRunner.Api.ICallbacks _resultWriter;
        public static void RegisterQualificationResultArtifact(string path)
        {
            if (_resultApi == null) _resultApi = ScriptableObject.CreateInstance<UnityEditor.TestTools.TestRunner.Api.TestRunnerApi>();
            if (_resultWriter != null) _resultApi.UnregisterCallbacks(_resultWriter);
            _resultWriter = new QualificationResultWriter(path);
            _resultApi.RegisterCallbacks(_resultWriter);
        }
        private sealed class QualificationResultWriter : UnityEditor.TestTools.TestRunner.Api.ICallbacks
        {
            private readonly string _path;
            public QualificationResultWriter(string path) { _path = path; }
            public void RunStarted(UnityEditor.TestTools.TestRunner.Api.ITestAdaptor test) { }
            public void TestStarted(UnityEditor.TestTools.TestRunner.Api.ITestAdaptor test) { }
            public void TestFinished(UnityEditor.TestTools.TestRunner.Api.ITestResultAdaptor result) { }
            public void RunFinished(UnityEditor.TestTools.TestRunner.Api.ITestResultAdaptor result)
            {
                UnityEditor.TestTools.TestRunner.Api.TestRunnerApi.SaveResultToFile(result, _path);
                _resultApi.UnregisterCallbacks(this);
            }
        }

        private static readonly Type Runtime = Type.GetType("EchoProtocol.Networking.Authority.MatchAuthorityRuntime, Assembly-CSharp", true);
        private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

        [Test]
        public void ReceiptHistoryIncludesMinionAndStalkerChangesAndSurvivesHold()
        {
            var go = new GameObject("AED receipt history");
            try
            {
                var runtime = go.AddComponent(Runtime);
                var dto = Type.GetType("EchoProtocol.AI.AED.AEDV02DecisionResultDto, Assembly-CSharp", true);
                var record = Runtime.GetMethod("RecordV02HudReceipt", Hidden);
                var initial = new double[12];
                initial[0] = 1.25; initial[1] = 18; initial[6] = 3;
                object Decision(int revision, double[] values)
                {
                    var item = Activator.CreateInstance(dto);
                    dto.GetField("applyStatus").SetValue(item, "APPLIED");
                    dto.GetField("planRevision").SetValue(item, revision);
                    dto.GetField("resolvedValues").SetValue(item, values);
                    return item;
                }
                record.Invoke(runtime, new[] { Decision(1, initial) });
                var next = (double[])initial.Clone(); next[0] = 1.38;
                record.Invoke(runtime, new[] { Decision(2, next) });
                next = (double[])next.Clone(); next[6] = 2; next[1] = 19.8;
                record.Invoke(runtime, new[] { Decision(4, next) });
                Runtime.GetMethod("RecordV02DebugDecision", Hidden).Invoke(runtime, new object[] { "HOST_COMMIT_REJECTED", "HOLD_SAFE_WINDOW_CLOSED", null });
                var history = (System.Collections.Generic.List<string>)Runtime.GetField("_v02HudChanges", Hidden).GetValue(runtime);
                Assert.That(history.Count, Is.EqualTo(3));
                Assert.That(history[0], Does.Contain("Detect"));
                Assert.That(history[1], Does.Contain("After-chase"));
                Assert.That(history[2], Does.Contain("Zone1MinionCap"));
                Assert.That(history[2], Does.Contain("3.00 -> 2.00"));
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void LastSuccessfulRuntimeChangeSurvivesRejectedDecisionAndUnknownGameplayStaysUnknown()
        {
            var go = new GameObject("AED success history");
            try
            {
                var runtime = go.AddComponent(Runtime);
                Runtime.GetField("_v02HudSuccess", Hidden).SetValue(runtime, "verified runtime speed 7.5 -> 7");
                Runtime.GetMethod("RecordV02DebugDecision", Hidden).Invoke(runtime, new object[] { "HOST_COMMIT_REJECTED", "HOLD_SOURCE_EXPIRED", null });
                Assert.That(Runtime.GetField("_v02HudSuccess", Hidden).GetValue(runtime), Is.EqualTo("verified runtime speed 7.5 -> 7"));
                Assert.That(Runtime.GetField("_v02HudLifecycle", Hidden).GetValue(runtime).ToString(), Does.Contain("Host committed NO"));
                Assert.That(Runtime.GetField("_v02HudLifecycle", Hidden).GetValue(runtime).ToString(), Does.Contain("Gameplay UNKNOWN"));
            }
            finally { UnityEngine.Object.DestroyImmediate(go); }
        }

        [Test]
        public void TriggerAgeDoesNotInventUnknownOrFutureTimes()
        {
            var elapsed = Runtime.GetMethod("HudElapsed", BindingFlags.Static | BindingFlags.NonPublic);
            var now = DateTime.UtcNow;
            Assert.That(elapsed.Invoke(null, new object[] { null, now }), Is.EqualTo("UNKNOWN"));
            Assert.That(elapsed.Invoke(null, new object[] { now.AddSeconds(1), now }), Is.EqualTo("UNKNOWN"));
            Assert.That(elapsed.Invoke(null, new object[] { now.AddSeconds(-5), now }), Does.StartWith("5"));
        }

        [TestCase(true, true, true, true)]
        [TestCase(true, true, false, false)]
        [TestCase(true, false, true, false)]
        [TestCase(false, true, true, false)]
        public void ToggleRequiresTheCompleteChord(bool zero, bool control, bool shift, bool expected)
        {
            var toggle = Runtime.GetMethod("V02HudToggleChord", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(toggle, Is.Not.Null);
            Assert.That(toggle.Invoke(null, new object[] { zero, control, shift }), Is.EqualTo(expected));
        }

        [Test]
        public void ReceiptRemainsExplicitlyGameplayUnverifiedAndHoldClearsAppliedStatus()
        {
            var objectUnderTest = new GameObject("AED HUD test");
            try
            {
                var runtime = objectUnderTest.AddComponent(Runtime);
                var record = Runtime.GetMethod("RecordV02DebugDecision", Hidden);
                Assert.That(record, Is.Not.Null);
                var decisionType = Type.GetType("EchoProtocol.AI.AED.AEDV02DecisionResultDto, Assembly-CSharp", true);
                var decision = Activator.CreateInstance(decisionType);
                decisionType.GetField("approvalStatus").SetValue(decision, "APPROVED");
                decisionType.GetField("applyStatus").SetValue(decision, "PENDING");
                decisionType.GetField("planRevision").SetValue(decision, 2);
                decisionType.GetField("decisionPoint").SetValue(decision, "SAFE_WINDOW");
                record.Invoke(runtime, new object[] { "DECISION_APPROVED", "APPROVED_REV02_PILOT", decision });
                Assert.That(Runtime.GetField("_v02HudApplication", Hidden).GetValue(runtime), Is.EqualTo("PENDING"));
                Assert.That(Runtime.GetField("_v02HudDecisionPoint", Hidden).GetValue(runtime), Is.EqualTo("SAFE_WINDOW"));
                decisionType.GetField("applyStatus").SetValue(decision, "APPLIED");
                record.Invoke(runtime, new object[] { "APPLY_RECEIPT", "APPROVED_REV02_PILOT", decision });
                StringAssert.Contains("GAMEPLAY UNVERIFIED", (string)Runtime.GetField("_v02HudReceipt", Hidden).GetValue(runtime));
                record.Invoke(runtime, new object[] { "DECISION_HOLD", "HOLD_INSUFFICIENT_EVIDENCE", null });
                Assert.That(Runtime.GetField("_v02HudApproval", Hidden).GetValue(runtime), Is.EqualTo("HOLD"));
                Assert.That(Runtime.GetField("_v02HudApplication", Hidden).GetValue(runtime), Is.EqualTo("NOT APPLICABLE"));
                Assert.That(Runtime.GetField("_v02HudDecisionPoint", Hidden).GetValue(runtime), Is.EqualTo("UNKNOWN"));
            }
            finally { UnityEngine.Object.DestroyImmediate(objectUnderTest); }
        }

        [Test]
        public void MatchResetClearsInitialAndPreviousSnapshots()
        {
            var objectUnderTest = new GameObject("AED HUD reset test");
            try
            {
                var runtime = objectUnderTest.AddComponent(Runtime);
                Runtime.GetField("_v02HudMatch", Hidden).SetValue(runtime, Guid.NewGuid());
                Runtime.GetField("_v02HudVisible", Hidden).SetValue(runtime, true);
                Runtime.GetField("_v02HudEffectiveRevision", Hidden).SetValue(runtime, 3);
                Runtime.GetField("_v02HudInitial", Hidden).SetValue(runtime, new double?[] { 9 });
                Runtime.GetField("_v02HudPrevious", Hidden).SetValue(runtime, new double?[] { 8 });
                ((bool[])Runtime.GetField("_v02HudMinionKnown", Hidden).GetValue(runtime))[0] = true;
                Runtime.GetMethod("TickV02DebugHud", Hidden).Invoke(runtime, null);
                Assert.That(Runtime.GetField("_v02HudEffectiveRevision", Hidden).GetValue(runtime), Is.EqualTo(0));
                Assert.That(Runtime.GetField("_v02HudInitial", Hidden).GetValue(runtime), Is.Null);
                Assert.That(Runtime.GetField("_v02HudPrevious", Hidden).GetValue(runtime), Is.Null);
                Assert.That(((bool[])Runtime.GetField("_v02HudMinionKnown", Hidden).GetValue(runtime))[0], Is.False);
                Assert.That(Runtime.GetField("_v02HudNextWorldScanAt", Hidden).GetValue(runtime), Is.EqualTo(0f),
                    "An unbound match must stop before searching or rebuilding snapshots.");
                Assert.That(Runtime.GetField("_v02HudSceneHandle", Hidden).GetValue(runtime), Is.EqualTo(SceneManager.GetActiveScene().handle.GetRawData()));
            }
            finally { UnityEngine.Object.DestroyImmediate(objectUnderTest); }
        }

        [Test]
        public void MissingEffectiveReadbackDisplaysUnknown()
        {
            var format = Runtime.GetMethod("HudValue", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(format, Is.Not.Null);
            Assert.That(format.Invoke(null, new object[] { null }), Is.EqualTo("UNKNOWN"));
        }

        [Test]
        public void FixedHostReadbackDoesNotRequireAV02Plan()
        {
            var source = Runtime.GetMethod("HudReadbackSource", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(source, Is.Not.Null);
            Assert.That(source.Invoke(null, new object[] { true, true, false, false }), Is.EqualTo("HOST LIVE"));
            Assert.That(source.Invoke(null, new object[] { false, false, true, true }), Is.EqualTo("CLIENT REPLICATED"));
            Assert.That(source.Invoke(null, new object[] { false, false, true, false }), Is.EqualTo("UNKNOWN"));
            Assert.That(source.Invoke(null, new object[] { true, false, true, true }), Is.EqualTo("UNKNOWN"));
        }

        [Test]
        public void AdaptiveSnapshotRequiresMatchingConsumerFingerprint()
        {
            var matches = Runtime.GetMethod("HudConsumerMatchesPlan", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(matches, Is.Not.Null);
            var match = Guid.NewGuid();
            object[] identity = { match, 2, "approved", match.ToString("D"), 2, "approved" };
            Assert.That(matches.Invoke(null, identity), Is.EqualTo(true));
            identity[5] = "different";
            Assert.That(matches.Invoke(null, identity), Is.EqualTo(false));
            identity[5] = "approved";
            identity[4] = 1;
            Assert.That(matches.Invoke(null, identity), Is.EqualTo(false));
            identity[4] = 2;
            identity[3] = Guid.NewGuid().ToString("D");
            Assert.That(matches.Invoke(null, identity), Is.EqualTo(false));
        }

        [Test]
        public void CabinetPermissionAndActualEncounterRemainSeparate()
        {
            var summary = Runtime.GetMethod("HudCabinetSummary", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(summary, Is.Not.Null);
            var text = (string)summary.Invoke(null, new object[] { true, false, null, "WarningLead" });
            StringAssert.Contains("Cabinet permission: start ON", text);
            StringAssert.Contains("before OFF", text);
            StringAssert.Contains("now UNKNOWN", text);
            StringAssert.Contains("actual encounter: WarningLead", text);
        }

        [Test]
        public void NarrowLayoutScalesAllColumnsIntoTheWindow()
        {
            var layout = Runtime.GetMethod("HudPanelRect", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(layout, Is.Not.Null);
            var narrow = (Rect)layout.Invoke(null, new object[] { 640, 480 });
            Assert.That(narrow.x, Is.GreaterThanOrEqualTo(640f * .33f));
            Assert.That(narrow.xMax, Is.LessThanOrEqualTo(628f));
            Assert.That(narrow.y, Is.EqualTo(12f));
            Assert.That(narrow.yMax, Is.LessThanOrEqualTo(468f));
            Assert.That(narrow.width / 980f, Is.GreaterThan(0f));
            var shortWindow = (Rect)layout.Invoke(null, new object[] { 1920, 300 });
            Assert.That(shortWindow.yMax, Is.LessThanOrEqualTo(288f));
            var wide = (Rect)layout.Invoke(null, new object[] { 1920, 1080 });
            Assert.That(wide.width, Is.EqualTo(980f));
            Assert.That(wide.xMax, Is.LessThanOrEqualTo(1908f));
        }

        [Test]
        public void HudUsesPlainLabelsWithoutChangingUnknownOrHoldMeaning()
        {
            var setting = Runtime.GetMethod("HudStalkerLabel", BindingFlags.Static | BindingFlags.NonPublic);
            var window = Runtime.GetMethod("HudWindowLabel", BindingFlags.Static | BindingFlags.NonPublic);
            var channel = Runtime.GetMethod("HudChannelLabel", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(setting, Is.Not.Null);
            Assert.That(window, Is.Not.Null);
            Assert.That(channel, Is.Not.Null);
            Assert.That(setting.Invoke(null, new object[] { AEDV02Key.DetectionAcquireSeconds }), Is.EqualTo("Detect time (s)"));
            Assert.That(window.Invoke(null, new object[] { "HOLD_GAMEPLAY_INACTIVE" }), Is.EqualTo("AED inactive"));
            Assert.That(window.Invoke(null, new object[] { "HOLD_RECEIPT_PENDING" }), Is.EqualTo("waiting for receipt"));
            Assert.That(window.Invoke(null, new object[] { "UNKNOWN" }), Is.EqualTo("UNKNOWN"));
            Assert.That(channel.Invoke(null, new object[] { "ResourceAccess" }), Is.EqualTo("resource routes"));
            Assert.That(channel.Invoke(null, new object[] { "UNKNOWN" }), Is.EqualTo("UNKNOWN"));
        }

        [Test]
        public void HiddenHudPreservesInitialAndPreviousEffectiveRevisions()
        {
            var objectUnderTest = new GameObject("AED HUD revision test");
            try
            {
                var runtime = objectUnderTest.AddComponent(Runtime);
                Assert.That(Runtime.GetField("_v02HudVisible", Hidden).GetValue(runtime), Is.EqualTo(false));
                var capture = Runtime.GetMethod("CaptureV02HudEffectiveRevision", Hidden);
                Assert.That(capture, Is.Not.Null);
                double?[] initial = { 8, 1, 1, 2, 18, 30 }, next = { 7, 1, 1, 2, 18, 30 };
                capture.Invoke(runtime, new object[] { 1, initial, false });
                capture.Invoke(runtime, new object[] { 2, next, true });
                Assert.That(((double?[])Runtime.GetField("_v02HudInitial", Hidden).GetValue(runtime))[0], Is.EqualTo(8));
                Assert.That(((double?[])Runtime.GetField("_v02HudPrevious", Hidden).GetValue(runtime))[0], Is.EqualTo(8));
                Assert.That(((double?[])Runtime.GetField("_v02HudApplied", Hidden).GetValue(runtime))[0], Is.EqualTo(7));
                capture.Invoke(runtime, new object[] { 4, new double?[] { 6, 1, 1, 2, 18, 30 }, true });
                Assert.That(Runtime.GetField("_v02HudPrevious", Hidden).GetValue(runtime), Is.Null,
                    "A missed revision cannot be reported as the previous effective snapshot.");
                Assert.That(((double?[])Runtime.GetField("_v02HudInitial", Hidden).GetValue(runtime))[0], Is.EqualTo(8));
            }
            finally { UnityEngine.Object.DestroyImmediate(objectUnderTest); }
        }

        [Test]
        public void ProductionBuildExcludesHudAndHooks()
        {
            const string guard = "#if UNITY_EDITOR || (DEVELOPMENT_BUILD && AED_V02_PILOT_HARNESS)";
            StringAssert.StartsWith(guard, File.ReadAllText("Assets/_Project/Scripts/Networking/Authority/MatchAuthorityRuntimeV02DebugHud.cs"));
            StringAssert.Contains(guard, File.ReadAllText("Assets/_Project/Scripts/Networking/Authority/MatchAuthorityRuntime.cs"));
            StringAssert.Contains(guard, File.ReadAllText("Assets/_Project/Scripts/Networking/Authority/MatchAuthorityRuntimeV02Coordinator.cs"));
        }
    }
}
