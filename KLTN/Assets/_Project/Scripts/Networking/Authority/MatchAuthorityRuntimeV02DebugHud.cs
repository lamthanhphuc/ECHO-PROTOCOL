#if UNITY_EDITOR || (DEVELOPMENT_BUILD && AED_V02_PILOT_HARNESS)
using System;
using System.Linq;
using EchoProtocol.AI.AED;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.AI.Stalker.Networking;
using EchoProtocol.TeamTools;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace EchoProtocol.Networking.Authority
{
    public sealed partial class MatchAuthorityRuntime
    {
        private static readonly AEDV02Key[] HudStalkerKeys =
        {
            AEDV02Key.ChaseSpeed, AEDV02Key.DetectionAcquireSeconds, AEDV02Key.HearingMultiplier,
            AEDV02Key.SearchSeconds, AEDV02Key.PostChaseCooldownSeconds, AEDV02Key.SpecialCooldownSeconds
        };
        private bool _v02HudVisible;
        private Guid _v02HudMatch;
        private int _v02HudEffectiveRevision;
        private double?[] _v02HudInitial;
        private double?[] _v02HudPrevious;
        private double?[] _v02HudApplied;
        private bool? _v02HudInitialCabinet;
        private bool? _v02HudPreviousCabinet;
        private bool? _v02HudAppliedCabinet;
        private string _v02HudStage = "NOT APPLICABLE";
        private string _v02HudReason = "NOT APPLICABLE";
        private string _v02HudDecisionPoint = "UNKNOWN";
        private string _v02HudApproval = "NOT APPLICABLE";
        private string _v02HudApplication = "NOT APPLICABLE";
        private string _v02HudReceipt = "UNVERIFIED";
        private string _v02HudLastAdjustment = "UNVERIFIED";
        private GUIStyle _v02HudLabel;
        private StalkerFusionRuntime _v02HudStalker;
        private PlayerSpawner _v02HudSpawner;
        private readonly int[] _v02HudMinionCounts = new int[3];
        private readonly double?[] _v02HudMinionCaps = new double?[3];
        private readonly bool[] _v02HudMinionKnown = new bool[3];
        private ulong _v02HudSceneHandle = ulong.MaxValue;
        private float _v02HudNextStalkerScanAt;
        private float _v02HudNextWorldScanAt;

        internal static bool V02HudToggleChord(bool zeroPressed, bool controlHeld, bool shiftHeld) =>
            zeroPressed && controlHeld && shiftHeld;

        private void TickV02DebugHud()
        {
            var keyboard = Keyboard.current;
            if (keyboard != null && V02HudToggleChord(keyboard.digit0Key.wasPressedThisFrame,
                keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed,
                keyboard.leftShiftKey.isPressed || keyboard.rightShiftKey.isPressed))
                _v02HudVisible = !_v02HudVisible;

            var state = NetworkMatchState.Instance;
            ulong sceneHandle = SceneManager.GetActiveScene().handle.GetRawData();
            if (_v02HudSceneHandle != sceneHandle)
            {
                _v02HudSceneHandle = sceneHandle;
                InvalidateV02HudWorldReferences();
            }
            if (_v02HudMatch != MatchId || MatchId == Guid.Empty || state == null || state.IsEnded)
            {
                _v02HudMatch = MatchId;
                _v02HudEffectiveRevision = 0;
                _v02HudInitial = _v02HudPrevious = _v02HudApplied = null;
                _v02HudInitialCabinet = _v02HudPreviousCabinet = _v02HudAppliedCabinet = null;
                _v02HudStage = _v02HudReason = _v02HudApproval = _v02HudApplication = "NOT APPLICABLE";
                _v02HudDecisionPoint = "UNKNOWN";
                _v02HudReceipt = _v02HudLastAdjustment = "UNVERIFIED";
                InvalidateV02HudWorldReferences();
            }
            if (MatchId == Guid.Empty || state == null || state.IsEnded) return;
            if (_v02HudVisible && Time.unscaledTime >= _v02HudNextWorldScanAt)
            {
                _v02HudNextWorldScanAt = Time.unscaledTime + 1f;
                if (!HasStateAuthority) _v02HudSpawner = null;
                else if (_v02HudSpawner == null) _v02HudSpawner = FindAnyObjectByType<PlayerSpawner>();
                int observedRevision = 0;
                bool planReady = state != null && state.TryReadV02Plan(MatchId, out _, out observedRevision);
                for (int zone = 1; zone <= 3; zone++)
                {
                    var key = zone == 1 ? AEDV02Key.Zone1MinionCap : zone == 2 ? AEDV02Key.Zone2MinionCap : AEDV02Key.Zone3AdaptiveMinionCap;
                    int index = zone - 1;
                    double cap = 0;
                    string[] ids = null;
                    _v02HudMinionKnown[index] = _v02HudSpawner != null && planReady &&
                        _v02HudSpawner.TryReadV02MinionCap(MatchId, observedRevision, key, out cap, out ids);
                    _v02HudMinionCaps[index] = _v02HudMinionKnown[index] ? cap : null;
                    _v02HudMinionCounts[index] = _v02HudMinionKnown[index] ? ids.Length : 0;
                }
            }
            if (!state.TryReadV02Plan(MatchId, out var plan, out var revision) ||
                _v02HudEffectiveRevision == revision) return;
            var stalker = HudStalker();
            if (stalker == null || !HudConsumerMatchesPlan(MatchId, revision, plan.Fingerprint(),
                stalker.V02ConsumerMatchId.ToString(), stalker.V02ConsumerRevision,
                stalker.V02ConsumerFingerprint.ToString())) return;
            var values = HudConsumerValues(stalker, IsHostBinding);
            if (values.All(x => !x.HasValue)) return;
            CaptureV02HudEffectiveRevision(revision, values, plan.Get(AEDV02Key.CabinetAmbushEnabled) == 1);
        }

        private void InvalidateV02HudWorldReferences()
        {
            _v02HudStalker = null;
            _v02HudSpawner = null;
            Array.Clear(_v02HudMinionKnown, 0, _v02HudMinionKnown.Length);
            Array.Clear(_v02HudMinionCaps, 0, _v02HudMinionCaps.Length);
            _v02HudNextStalkerScanAt = _v02HudNextWorldScanAt = 0;
        }

        private void CaptureV02HudEffectiveRevision(int revision, double?[] values, bool cabinetEnabled)
        {
            if (revision <= _v02HudEffectiveRevision || values == null || values.Length != HudStalkerKeys.Length) return;
            bool consecutive = _v02HudEffectiveRevision == revision - 1;
            _v02HudPrevious = consecutive ? _v02HudApplied : null;
            _v02HudPreviousCabinet = consecutive ? _v02HudAppliedCabinet : null;
            _v02HudApplied = (double?[])values.Clone();
            _v02HudAppliedCabinet = cabinetEnabled;
            if (revision == 1)
            {
                _v02HudInitial = (double?[])values.Clone();
                _v02HudInitialCabinet = cabinetEnabled;
            }
            _v02HudEffectiveRevision = revision;
        }

        private void RecordV02DebugDecision(string stage, string reason, AEDV02DecisionResultDto decision)
        {
            _v02HudStage = stage ?? "UNKNOWN";
            _v02HudReason = string.IsNullOrEmpty(reason) ? "UNKNOWN" : reason;
            _v02HudDecisionPoint = decision?.decisionPoint ?? "UNKNOWN";
            if (stage?.Contains("HOLD") == true)
            {
                _v02HudApproval = "HOLD";
                _v02HudApplication = "NOT APPLICABLE";
                _v02HudReceipt = "UNVERIFIED";
            }
            else if (decision != null)
            {
                _v02HudApproval = decision.approvalStatus ?? "UNKNOWN";
                _v02HudApplication = decision.applyStatus ?? "UNKNOWN";
                _v02HudReceipt = stage == "APPLY_RECEIPT" && decision.applyStatus == "APPLIED"
                    ? "RECEIPT VERIFIED; GAMEPLAY UNVERIFIED" : "UNVERIFIED";
                if (stage == "APPLY_RECEIPT" && decision.applyStatus == "APPLIED")
                    _v02HudLastAdjustment = "revision " + decision.planRevision + " receipt verified; gameplay UNVERIFIED";
            }
        }

        private StalkerFusionRuntime HudStalker()
        {
            var runner = _bootstrap?.Runner;
            if (runner == null) return null;
            if (_v02HudStalker != null && _v02HudStalker.Runner == runner && _v02HudStalker.Object != null &&
                _v02HudStalker.Object.IsValid && IsHostBinding == _v02HudStalker.HasStateAuthorityForDebug)
                return _v02HudStalker;
            if (Time.unscaledTime < _v02HudNextStalkerScanAt) return null;
            _v02HudNextStalkerScanAt = Time.unscaledTime + 1f;
            _v02HudStalker = FindObjectsByType<StalkerFusionRuntime>()
                .Where(x => x != null && x.Runner == runner && x.Object != null && x.Object.IsValid &&
                    IsHostBinding == x.HasStateAuthorityForDebug)
                .OrderBy(x => x.Object.Id.ToString(), StringComparer.Ordinal).FirstOrDefault();
            return _v02HudStalker;
        }

        private static bool HudConsumerMatchesPlan(Guid match, int revision, string fingerprint,
            string consumerMatch, int consumerRevision, string consumerFingerprint) =>
            match != Guid.Empty && revision > 0 && revision == consumerRevision &&
            string.Equals(consumerMatch, match.ToString("D"), StringComparison.Ordinal) &&
            string.Equals(consumerFingerprint, fingerprint, StringComparison.Ordinal);

        private static string HudReadbackSource(bool host, bool authority, bool replicated, bool sameMatch) =>
            host && authority ? "HOST LIVE" : !host && !authority && replicated && sameMatch ? "CLIENT REPLICATED" : "UNKNOWN";

        private static double?[] HudConsumerValues(StalkerFusionRuntime stalker, bool host)
        {
            var values = new double?[HudStalkerKeys.Length];
            for (int i = 0; i < values.Length; i++)
            {
                double actual;
                bool read = host
                    ? stalker.TryReadV02ConsumerValue(HudStalkerKeys[i], out actual)
                    : stalker.TryReadReplicatedV02ConsumerValue(HudStalkerKeys[i], out actual);
                if (read)
                    values[i] = actual;
            }
            return values;
        }

        private void OnGUI()
        {
            if (!_v02HudVisible || !Application.IsPlaying(gameObject)) return;
            var originalMatrix = GUI.matrix;
            var panel = HudPanelRect(Screen.width, Screen.height);
            float scale = panel.width / 980f;
            GUI.matrix = Matrix4x4.TRS(new Vector3(panel.x, panel.y, 0f), Quaternion.identity,
                new Vector3(scale, scale, 1f)) * originalMatrix;
            try
            {
            _v02HudLabel ??= new GUIStyle(GUI.skin.label) { fontSize = 13, wordWrap = false };
            float x = 14, y = 14, line = 18;
            GUI.Box(new Rect(0, 0, 980, 560), GUIContent.none);
            void Row(string text, Color? color = null)
            {
                _v02HudLabel.normal.textColor = color ?? Color.white;
                GUI.Label(new Rect(x, y, 952, line), text, _v02HudLabel);
                y += line;
            }

            var state = NetworkMatchState.Instance;
            AEDV02Plan plan = null;
            int revision = 0;
            bool planReady = MatchId != Guid.Empty && state != null && state.TryReadV02Plan(MatchId, out plan, out revision);
            var stalker = HudStalker();
            bool consumerReady = planReady && stalker != null && HudConsumerMatchesPlan(MatchId, revision,
                plan.Fingerprint(), stalker.V02ConsumerMatchId.ToString(), stalker.V02ConsumerRevision,
                stalker.V02ConsumerFingerprint.ToString());
            bool sameConsumerMatch = stalker != null && MatchId != Guid.Empty &&
                stalker.V02ConsumerMatchId.ToString() == MatchId.ToString("D");
            string readback = stalker == null ? "UNKNOWN" : HudReadbackSource(IsHostBinding,
                stalker.HasStateAuthorityForDebug, stalker.V02ConsumerRevision > 0, sameConsumerMatch);
            var source = LastVerifiedV02Source;
            DateTime ended = default;
            bool datedSource = source != null && DateTime.TryParse(source.sourceEndedAtUtc, out ended);
            double sourceAge = datedSource ? (DateTime.UtcNow - ended.ToUniversalTime()).TotalSeconds : double.NaN;
            bool currentSource = datedSource && sourceAge >= 0 && sourceAge <= V02EvidenceMaxAge;
            string mode = RequestedScenarioResolutionMode == ScenarioResolutionMode.Fixed ? "Fixed" :
                state == null || !state.HasAppliedScenarioConfig ? "UNKNOWN" :
                state.ScenarioConfigSourceValue == 0 ? "Fixed Fallback" : "Adaptive";
            string window = !V02GameplayActive ? "HOLD_GAMEPLAY_INACTIVE" : state == null ? "HOLD_NO_MATCH_STATE" :
                _v02DecisionBusy ? "HOLD_DECISION_BUSY" : _v02PendingApproval != null ? "HOLD_RECEIPT_PENDING" :
                state.V02SafeWindowBlocker();
            Row("AED DEBUG  /  Ctrl+Shift+0 to hide  /  read only", new Color(.65f, .86f, 1f));
            Row($"Match: {mode}  |  AED: {(V02GameplayActive ? "ON" : IsHostBinding ? "HOLD" : "HOST UNKNOWN")}  |  source: {readback}");
            Row($"Plan: {(planReady ? "rev " + revision : "none")}  |  runtime match: {(consumerReady ? "yes" : planReady ? "unverified" : "not applicable")}");
            Row($"Approved: {_v02HudApproval}  |  Applied: {_v02HudApplication}  |  Evidence: {_v02HudReceipt}");
            Row($"Latest decision: {_v02HudStage}  |  why: {HudWindowLabel(_v02HudReason)}");
            Row($"Decision point: {_v02HudDecisionPoint}  |  source age: {(datedSource ? sourceAge.ToString("0.0") + "s" : "UNKNOWN")} / {V02EvidenceMaxAge:0}s");
            Row($"Capture: {(IsHostBinding ? V02CaptureExclusion : "HOST UNKNOWN")}  |  cause: {(IsHostBinding ? V02CaptureExclusionDetail ?? "none" : "HOST UNKNOWN")}");
            Row($"Zone: {(source != null && currentSource ? source.zone.ToString() : "UNKNOWN")}  |  phase: {state?.CurrentPhase.ToString() ?? "UNKNOWN"}  |  next change: {HudWindowLabel(window)}");
            Row("PRESSURE  /  recent gameplay evidence", new Color(.65f, .86f, 1f));
            if (!currentSource || source.players == null || source.players.Length == 0)
                Row("Score: UNKNOWN  |  evidence: " + (V02SourceHoldReason ?? "NOT AVAILABLE"));
            else
            {
                var strongest = source.players.OrderByDescending(p => p.score).First();
                string[] names = { "Stalker", "Minion", "Down", "Resource", "Objective" };
                string[] gaps = source.missingChannels ?? Array.Empty<string>();
                bool lowerBound = !source.pressureComplete && gaps.Length == 1 && gaps[0] == "ResourceAccess";
                string components = string.Join("  ", names.Select((name, i) => name + "=" +
                    (strongest.components is not { Length: 5 } || gaps.Contains("MinimumObservation") ||
                     i == 1 && gaps.Contains("MinionDeaths") || i == 3 && (gaps.Contains("ResourceAccess") || gaps.Contains("ResourceNeedOutsideRevive")) ||
                     i == 4 && gaps.Contains("ObjectiveThreatInterruption") ? "UNKNOWN" : strongest.components[i].ToString("0.00"))));
                Row($"Score: {(source.pressureComplete ? "verified " + strongest.score.ToString("0.00") : lowerBound ? "at least " + strongest.score.ToString("0.00") : "UNKNOWN")}  |  missing evidence: {(gaps.Length == 0 ? "none" : string.Join(", ", gaps.Select(HudChannelLabel)))}");
                Row(components);
            }
            Row("STALKER  /  actual values from " + readback, new Color(.65f, .86f, 1f));
            void TableRow(string name, string fixedText, string initialText, string previousText, string currentText, string deltaText, bool changed = false)
            {
                _v02HudLabel.normal.textColor = changed ? Color.yellow : Color.white;
                float[] positions = { x, x + 200, x + 345, x + 490, x + 635, x + 780 };
                string[] cells = { name, fixedText, initialText, previousText, currentText, deltaText };
                for (int column = 0; column < cells.Length; column++)
                    GUI.Label(new Rect(positions[column], y, column == 0 ? 190 : column == 5 ? 160 : 140, line), cells[column], _v02HudLabel);
                y += line;
            }
            TableRow("Setting", "Fixed", "At start", "Before", "Now", "Change");
            var actualValues = readback == "UNKNOWN" ? null : HudConsumerValues(stalker, readback == "HOST LIVE");
            for (int i = 0; i < HudStalkerKeys.Length; i++)
            {
                double? fixedValue = IsHostBinding && HasBinding ? V02Baseline(HudStalkerKeys[i]) : null;
                double? initial = _v02HudInitial?[i], previous = _v02HudPrevious?[i], actual = actualValues?[i];
                double? delta = actual - (previous ?? fixedValue);
                TableRow(HudStalkerLabel(HudStalkerKeys[i]), HudValue(fixedValue), HudValue(initial), HudValue(previous),
                    HudValue(actual), HudValue(delta), delta.HasValue && Math.Abs(delta.Value) > .0001);
            }
            bool? cabinet = planReady ? plan.Get(AEDV02Key.CabinetAmbushEnabled) == 1 : null;
            Row(HudCabinetSummary(_v02HudInitialCabinet, _v02HudPreviousCabinet, cabinet,
                stalker == null ? "UNKNOWN" : ((AEDV02CabinetPhase)stalker.CabinetPhaseValue).ToString()));
            var agent = stalker?.GetComponentInChildren<NavMeshAgent>();
            Row($"Live: {(stalker == null ? "UNKNOWN" : stalker.ReplicatedState.ToString())}  |  target: {(stalker == null ? "UNKNOWN" : stalker.TargetPlayer.IsRealPlayer ? "player" : "none")}  |  moving: {(agent == null ? "UNKNOWN" : agent.velocity.magnitude.ToString("0.00"))} m/s");
            Row("TEAM SUPPORT  /  actual world state", new Color(.65f, .86f, 1f));
            Row("Minions active / cap: " + string.Join("  ", Enumerable.Range(1, 3).Select(zone =>
            {
                int index = zone - 1;
                return "Z" + zone + " " + (_v02HudMinionKnown[index] ? _v02HudMinionCounts[index].ToString() : "UNKNOWN") + "/" +
                    (_v02HudMinionCaps[index]?.ToString("0") ?? "UNKNOWN");
            })));
            var supply = _bootstrap?.Runner == null ? null : TeamToolWorldSpawn.ReadV02Supply(_bootstrap.Runner, MatchId);
            Row($"Supplies: grade {(supply == null ? "UNKNOWN" : supply.ReservationGrade.ToString())}  |  optional tool budget {(supply == null ? "UNKNOWN" : supply.OptionalBudget.ToString())}");
            Row($"Support used: {(currentSource ? (AEDV02PilotOpportunities.OrdinarySupportQuota - source.ordinarySupportRemaining).ToString() : "UNKNOWN")} ordinary / {(currentSource ? (AEDV02PilotOpportunities.EmergencySupportQuota - source.emergencySupportRemaining).ToString() : "UNKNOWN")} emergency  |  left: {(currentSource ? source.ordinarySupportRemaining.ToString() : "UNKNOWN")}/{(currentSource ? source.emergencySupportRemaining.ToString() : "UNKNOWN")}");
            Row("Last adjustment: " + _v02HudLastAdjustment);
            Row("Parameter / receipt / gameplay: " + _v02HudApplication + " / " + _v02HudReceipt + " / UNVERIFIED");
            Row("Yellow = setting changed. Gameplay effect needs separate evidence.", new Color(.8f, .8f, .8f));
            }
            finally { GUI.matrix = originalMatrix; }
        }

        private static Rect HudPanelRect(int width, int height)
        {
            const float margin = 12f;
            float reservedLeft = width * .33f;
            float scale = Mathf.Min(1f, Mathf.Max(0f, (width - reservedLeft - 2f * margin) / 980f),
                Mathf.Max(0f, (height - 2f * margin) / 560f));
            return new Rect(width - margin - 980f * scale, margin, 980f * scale, 560f * scale);
        }
        private static string HudValue(double? value) => value.HasValue ? value.Value.ToString("0.00") : "UNKNOWN";
        private static string HudWindowLabel(string reason) => reason switch
        {
            "OPEN" => "open",
            "HOLD_GAMEPLAY_INACTIVE" => "AED inactive",
            "HOLD_NO_MATCH_STATE" => "match state unknown",
            "HOLD_DECISION_BUSY" => "decision in progress",
            "HOLD_RECEIPT_PENDING" => "waiting for receipt",
            "HOLD_MATCH_NOT_RUNNING_OR_NOT_HOST" => "match not running or not Host",
            "HOLD_MINION_ENGAGED" => "minion pursuing a player",
            "HOLD_OBJECTIVE_BUSY" => "objective in progress",
            "HOLD_ROSTER_OR_OBJECTIVE_BUSY" => "roster changed or objective in progress",
            "HOLD_STALKER_ENGAGED" => "Stalker encounter active",
            "HOLD_PLAYER_UNSAFE" => "player down, caught or reviving",
            "HOLD_SAFE_WINDOW_GATES" => "waiting for safe window",
            _ => reason
        };
        private static string HudStalkerLabel(AEDV02Key key) => key switch
        {
            AEDV02Key.ChaseSpeed => "Chase speed (m/s)",
            AEDV02Key.DetectionAcquireSeconds => "Detect time (s)",
            AEDV02Key.HearingMultiplier => "Hearing (x)",
            AEDV02Key.SearchSeconds => "Search time (s)",
            AEDV02Key.PostChaseCooldownSeconds => "After-chase pause (s)",
            AEDV02Key.SpecialCooldownSeconds => "Special pause (s)",
            _ => key.ToString()
        };
        private static string HudChannelLabel(string channel) => channel switch
        {
            "ResourceAccess" => "resource routes",
            "ResourceNeedOutsideRevive" => "resource need",
            "MinimumObservation" => "observation time",
            "MinionDeaths" => "minion events",
            "ObjectiveThreatInterruption" => "objective interruptions",
            _ => channel
        };
        private static string HudFlag(bool? value) => value.HasValue ? value.Value ? "ON" : "OFF" : "UNKNOWN";
        private static string HudCabinetSummary(bool? initial, bool? previous, bool? current, string encounterPhase) =>
            $"Cabinet permission: start {HudFlag(initial)}  |  before {HudFlag(previous)}  |  now {HudFlag(current)}  |  actual encounter: {encounterPhase}";
    }
}
#endif
