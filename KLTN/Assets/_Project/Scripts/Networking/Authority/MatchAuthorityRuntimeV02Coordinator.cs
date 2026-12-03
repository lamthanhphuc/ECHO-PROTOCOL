using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EchoProtocol.AI.AED;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.AI.Stalker.Networking;
using EchoProtocol.Auth;
using EchoProtocol.Gameplay;
using UnityEngine;

namespace EchoProtocol.Networking.Authority
{
    public sealed partial class MatchAuthorityRuntime
    {
        private AEDV02DecisionRequestDto _v02StagedRequest;
        private AEDV02DecisionResultDto _v02StagedApproval;
        private AEDV02DecisionRequestDto _v02PendingRequest;
        private AEDV02DecisionResultDto _v02PendingApproval;
        private AEDV02ReceiptDto _v02Receipt;
        private bool _v02DecisionBusy;
        private bool _v02ReceiptBusy;
        private float _v02NextReceiptAt;
        private string _v02EvaluatedSource;
        private int _v02WindowSequence;
        private int _v02CoordinatorGeneration;
        private AEDV02PlanCommitSource _v02CommitSource;
        private DateTime _v02CommittedAtUtc;
        private string _v02CommitPhase;
        private bool _v02CommitEnqueued;
        public bool V02Zone3SpawnEntitled { get; private set; }
        private readonly HashSet<Guid> _v02Aborts = new HashSet<Guid>();
        private readonly HashSet<Guid> _v02CommittedAborts = new HashSet<Guid>();
        private AEDV02ConfigurationDto _v02Configuration;
        internal AEDV02ConfigurationDto V02Configuration => _v02Configuration;
        public bool HasStagedV02PreMatch => _v02StagedApproval != null;
        internal double V02EvidenceMaxAge => _v02Configuration?.evidenceMaxAgeSeconds ?? AEDV02PilotPolicy.EvidenceMaxAgeSeconds;
        private bool V02TierAllowed(AEDV02Key key, double value) =>
            AEDV02Plan.AllowedValues(key).Contains(value) &&
            (_v02Configuration == null || _v02Configuration.parameters[(int)key].tiers.Contains(value)) &&
            (!HasAutomaticBalance ? key switch
            {
                AEDV02Key.Zone1MinionCap => value <= 1,
                AEDV02Key.Zone2MinionCap => value <= 2,
                AEDV02Key.Zone3AdaptiveMinionCap => value >= 0,
                AEDV02Key.OptionalToolBudget => value is >= 0 and <= 2,
                _ => true
            } : key == AEDV02Key.OptionalToolBudget ?
                TryResolveV02ToolMask(value, AEDv2Authority.V02InitialOptionalBudget, out _) :
                TryResolveV02Value(key, value, out _));

        internal bool V02DecisionsFrozen { get; private set; }
        internal bool V02CabinetPolicyEnabled => HasAutomaticBalance
            ? _v02Configuration?.cabinetAmbushEnabled == true
            : ScenarioConfigAuthorityRuntime.Instance?.RuntimeSettings?.CabinetAmbushEnabled == true;

        private bool V02GameplayActive => CanRunV02Gameplay(RequestedScenarioResolutionMode);

        private bool CanRunV02Gameplay(ScenarioResolutionMode mode) =>
            !V02DecisionsFrozen && IsHostBinding && mode == ScenarioResolutionMode.Adaptive &&
            Difficulty == MatchDifficulty.Normal && ScenarioConfigAuthorityRuntime.Instance?.RuntimeSettings?.PacingV02GameplayEnabled == true;

        public async Task StageV02PreMatchAsync(string targetScene, CancellationToken cancellation)
        {
            var mode = RequestedScenarioResolutionModeForScene(targetScene);
            if (!CanRunV02Gameplay(mode))
            {
                V02Log("PREMATCH_HOLD", $"HOLD_GAMEPLAY_INACTIVE host={IsHostBinding} mode={mode} difficulty={Difficulty} enabled={ScenarioConfigAuthorityRuntime.Instance?.RuntimeSettings?.PacingV02GameplayEnabled}");
                return;
            }
            if (!AEDV02SceneSource.TryLoad(out _, out var scene))
            {
                V02Log("PREMATCH_HOLD", "HOLD_UNTRUSTED_SCENE_MANIFEST");
                return;
            }
            var snapshot = BackendAdaptiveInputSnapshotProvider.Current;
            if (snapshot == null || snapshot.SnapshotValidity != "Valid" && !snapshot.HasCurrentColdStartProfileOnly)
            { V02Log("PREMATCH_HOLD", "HOLD_INVALID_SNAPSHOT"); return; }
            var match = MatchId;
            var runtime = ScenarioConfigAuthorityRuntime.Instance;
            _v02Configuration = null;
            bool staged = runtime.TryGetStagedBackendPreMatch(match, out var decision, out var candidate);
            if (staged && decision.usedFixedFallback) return;
            var api = new AEDV02ApiService(AuthRuntime.EnsureExists().Client);
            var baseline = AEDV02Plan.Normal();
            if (staged && decision.IsManaged)
            {
                var pending = api.Configuration(match);
                if (await Task.WhenAny(pending, Task.Delay(TimeSpan.FromSeconds(AEDV02PilotPolicy.EvidenceMaxAgeSeconds), cancellation)) != pending ||
                    MatchId != match || cancellation.IsCancellationRequested) return;
                var response = await pending;
                var config = response?.Data?.data;
                if (response?.IsSuccess != true || config?.version != decision.policyConfigVersion ||
                    config.parameters?.Length != Enum.GetValues(typeof(AEDV02Key)).Length ||
                    config.parameters.Any(x => x?.tiers == null) || config.pressureWeights?.Length != 5) return;
                try { baseline = new AEDV02Plan(config.baseline); }
                catch (ArgumentException) { return; }
                _v02Configuration = config;
            }
            int optional = staged ? candidate.SupportItemBudget : 0;
            if (optional < 0 || optional > 2) { V02Log("PREMATCH_HOLD", "HOLD_UNREGISTERED_INITIAL_SUPPLY"); return; }
            var plan = baseline.With(AEDV02Key.OptionalToolBudget, optional);
            if (_v02Configuration == null)
                plan = plan.With(AEDV02Key.CabinetAmbushEnabled, snapshot.SnapshotValidity == "Valid" && V02CabinetPolicyEnabled ? 1 : 0);
            else if (plan.Get(AEDV02Key.CabinetAmbushEnabled) == 1 && !V02CabinetPolicyEnabled)
                return;
            if (staged && (decision.IsManaged ? decision.preMatchRule == "AED-PRE-030-BOTH-HIGH-INCREASE"
                : candidate.MonsterParameters.ChaseSpeed != FixedDirector.FixedBaselineChaseSpeed))
            {
                var approvedSpeed = candidate.MonsterParameters.ChaseSpeed;
                if (!AEDV02Plan.TryMapPreMatchChaseIncrease(approvedSpeed == 8d ? 7.5d : FixedDirector.FixedBaselineChaseSpeed, approvedSpeed, out var speed))
                    return;
                plan = plan.With(AEDV02Key.ChaseSpeed, !HasAutomaticBalance || V02TierAllowed(AEDV02Key.ChaseSpeed, speed)
                    ? speed : AEDV02Plan.Normal().Get(AEDV02Key.ChaseSpeed));
            }
            else if (HasAutomaticBalance && staged && decision.IsManaged &&
                decision.preMatchRule == "AED-PRE-010-SURVIVAL-LOW-RELIEVE")
            {
                plan = plan.With(AEDV02Key.ChaseSpeed, plan.PreMatchReliefChase(V02TierAllowed));
            }
            else if (_v02Configuration == null)
            {
                var profileRequest = api.Profile(match, scene);
                if (await Task.WhenAny(profileRequest, Task.Delay(TimeSpan.FromSeconds(AEDV02PilotPolicy.EvidenceMaxAgeSeconds))) == profileRequest)
                {
                    var profile = await profileRequest;
                    if (profile?.IsSuccess == true && profile.Data?.success == true && profile.Data.data?.contractVersion == AEDV02PilotOpportunities.Version &&
                        profile.Data.data.increaseAxes?.Contains("Stalker") == true && !plan.ReservesCabinetBudget(1))
                        plan = plan.With(AEDV02Key.DetectionAcquireSeconds, 1);
                }
            }
            if (HasAutomaticBalance)
                plan = plan.ForRelativePreMatch((key, tier) => TryResolveV02Value(key, tier, out _));
            if (MatchId != match || cancellation.IsCancellationRequested) return;
            var request = BuildV02Request(AEDV02Plan.Normal(), plan, 0, AEDV02DecisionPoint.PRE_MATCH, 0, "CORE_COLLECTION", null, scene);
            var approval = await RequestV02ApprovalAsync(match, request);
            if (cancellation.IsCancellationRequested ||
                !CanRunV02Gameplay(RequestedScenarioResolutionModeForScene(targetScene)) ||
                MatchId != match || request.rosterIdentity != AEDv2RosterIdentity)
            { QueueV02Abort(match, request); return; }
            if (approval?.approvalStatus != "APPROVED") return;
            _v02StagedRequest = request; _v02StagedApproval = approval;
            V02Log("PREMATCH_STAGED", approval.reasonCode, approval);
        }

        public void CommitStagedV02PreMatch(NetworkMatchState state)
        {
            var request = _v02StagedRequest; var approval = _v02StagedApproval;
            _v02StagedRequest = null; _v02StagedApproval = null;
            if (request == null) return;
            if (!V02GameplayActive || state.ScenarioSupportItemBudget != request.planValues[(int)AEDV02Key.OptionalToolBudget] ||
                !state.TryCommitV02Authoritative(request, approval, out var reason))
            { V02Log("PREMATCH_HOLD", "HOLD_PREMATCH_REVALIDATION"); QueueV02Abort(MatchId, request); return; }
            AwaitV02Consumer(request, approval, AEDV02Plan.Normal());
        }

        public void ClearStagedV02PreMatch()
        {
            if (_v02StagedRequest != null) QueueV02Abort(MatchId, _v02StagedRequest);
            _v02StagedRequest = null; _v02StagedApproval = null;
        }

        private AEDV02DecisionRequestDto BuildV02Request(AEDV02Plan previous, AEDV02Plan next, int revision,
            AEDV02DecisionPoint point, int sequence, string targetPhase, AEDV02SourceResultDto source, string scene)
        {
            var snapshot = BackendAdaptiveInputSnapshotProvider.Current;
            return new AEDV02DecisionRequestDto
            {
                decisionId = Guid.NewGuid().ToString("D"), phaseOrdinal = source?.phaseOrdinal ?? 0,
                supportsRelativePreMatchRelief = HasAutomaticBalance && point == AEDV02DecisionPoint.PRE_MATCH,
                decisionPoint = point.ToString(), windowSequence = sequence,
                windowId = AEDV02Plan.WindowId(MatchId, source?.phaseOrdinal ?? 0, point, sequence, source?.startTick ?? 0, source?.endTick ?? 0, source?.fingerprint ?? string.Empty),
                expectedPlanRevision = revision, previousPlanFingerprint = previous.Fingerprint(), planValues = next.ToArray(),
                snapshotId = snapshot.SnapshotId.ToString("D"), snapshotFingerprint = snapshot.SnapshotFingerprint,
                rosterIdentity = AEDv2RosterIdentity, sourceFingerprint = source?.fingerprint ?? string.Empty,
                startTick = source?.startTick ?? 0, endTick = source?.endTick ?? 0, sceneManifestFingerprint = scene,
                policyVersion = AEDV02PilotPolicy.Version, catalogVersion = AEDV02Plan.CatalogVersion,
                resolutionMode = "Adaptive", difficulty = "Normal", targetPhaseName = targetPhase
            };
        }

        private async Task<AEDV02DecisionResultDto> RequestV02ApprovalAsync(Guid match, AEDV02DecisionRequestDto request)
        {
            try
            {
                var backendTimeout = TimeSpan.FromSeconds(AEDV02PilotPolicy.EvidenceMaxAgeSeconds);
                var timeout = backendTimeout;
                if (request.decisionPoint != "PRE_MATCH")
                {
                    var source = LastVerifiedV02Source;
                    if (source == null || source.fingerprint != request.sourceFingerprint ||
                        !DateTime.TryParse(source.sourceEndedAtUtc, out var ended))
                    { V02Log("DECISION_HOLD", "HOLD_SOURCE_IDENTITY_CHANGED"); return null; }
                    var remaining = ended.ToUniversalTime().AddSeconds(V02EvidenceMaxAge) - DateTime.UtcNow;
                    if (remaining <= TimeSpan.Zero)
                    { _v02NextSourcePollTick = 0; V02Log("DECISION_HOLD", "HOLD_SOURCE_EXPIRED"); return null; }
                    if (remaining < timeout) timeout = remaining;
                }
                var pending = new AEDV02ApiService(AuthRuntime.EnsureExists().Client).Submit(match, request);
                if (await Task.WhenAny(pending, Task.Delay(timeout)) != pending)
                {
                    if (timeout < backendTimeout) _v02NextSourcePollTick = 0;
                    V02Log("DECISION_HOLD", timeout < backendTimeout ? "HOLD_SOURCE_EXPIRED_AWAITING_APPROVAL" : "HOLD_BACKEND_TIMEOUT");
                    QueueV02Abort(match, request);
                    return null;
                }
                var response = await pending;
                if (response == null || !response.IsSuccess || response.Data?.success != true || response.Data.data == null)
                { V02Log("DECISION_HOLD", response?.Data?.message ?? response?.Message ?? "HOLD_BACKEND_UNAVAILABLE"); QueueV02Abort(match, request); return null; }
                var approval = response.Data.data;
                V02Log("DECISION", approval.reasonCode, approval);
                return approval;
            }
            catch (Exception ex) { V02Log("DECISION_HOLD", "HOLD_BACKEND_REQUEST_FAILED:" + ex.GetType().Name); QueueV02Abort(match, request); return null; }
        }

        private bool TryProposeV02(NetworkMatchState state, int placementZone, out AEDV02Plan previous, out AEDV02Plan next, out int revision, out AEDV02SourceResultDto source)
        {
            source = LastVerifiedV02Source; next = null; previous = null; revision = 0;
            if (V02CaptureExclusion != "NONE" || !AEDv2Authority.TryGetV02(MatchId, out previous, out revision) || source?.players == null ||
                source.planRevision != revision || source.planFingerprint != previous.Fingerprint() || source.rosterIdentity != AEDv2RosterIdentity ||
                !DateTime.TryParse(source.sourceEndedAtUtc, out var ended) || DateTime.UtcNow - ended.ToUniversalTime() > TimeSpan.FromSeconds(V02EvidenceMaxAge) ||
                !source.safeWindow || !ValidReliefPressureSource(source)) return false;
            bool resourceAccessUnknown = source.missingChannels?.Contains("ResourceAccess", StringComparer.Ordinal) == true;
            if (TryProposeEvidenceRelief(state, source, previous, revision, resourceAccessUnknown, placementZone, out next)) return true;
            var grade = previous.Get(AEDV02Key.ResourceGrade);
            if (!source.pressureComplete || source.opportunityContractVersion != AEDV02PilotOpportunities.Version ||
                source.teamPressureStatus != "Verified" || source.teamPressureTier < 3 ||
                source.players.Any(x => x.score >= (_v02Configuration?.increasePressureCeiling ?? .25)) ||
                source.recentDownUsers?.Length > 0 || source.logicalPhase == 4 || source.increaseAxes == null) return false;
            // Pilot Cabinet sessions keep their single positive slot available for the native encounter.
            if (previous.ReservesCabinetBudget(source.zone)) return false;
            var supply = EchoProtocol.TeamTools.TeamToolWorldSpawn.ReadV02Supply(_bootstrap.Runner, MatchId);
            int initial = HasAutomaticBalance ? AEDv2Authority.V02InitialOptionalBudget : supply?.InitialOptionalBudget ?? 0;
            var normal = AEDV02Plan.Normal();
            if (source.zone == 3 && source.phaseName == "ZONE_3_FIND_FRIGATE" && source.increaseAxes.Contains("Minion") &&
                previous.Get(AEDV02Key.Zone3AdaptiveMinionCap) < 1 &&
                V02TierAllowed(AEDV02Key.Zone3AdaptiveMinionCap, previous.Get(AEDV02Key.Zone3AdaptiveMinionCap) + 1))
            {
                foreach (AEDV02Key key in Enum.GetValues(typeof(AEDV02Key)))
                    if ((int)key < 6 && AEDV02Plan.IsAdverse(key, normal.Get(key), previous.Get(key)))
                    { if (V02TierAllowed(key, normal.Get(key))) { next = previous.With(key, normal.Get(key)); return true; } }
                if (previous.PositiveTokens(initial, HasAutomaticBalance) == 0)
                { next = previous.With(AEDV02Key.Zone3AdaptiveMinionCap, previous.Get(AEDV02Key.Zone3AdaptiveMinionCap) + 1); return true; }
            }
            if (HasAutomaticBalance && previous.PositiveTokens(initial, true) == 0)
            {
                if (source.increaseAxes.Contains("Stalker"))
                {
                    if (source.zone is 1 or 2 && V02CabinetPolicyEnabled &&
                        V02TierAllowed(AEDV02Key.CabinetAmbushEnabled, 1))
                    { next = previous.With(AEDV02Key.CabinetAmbushEnabled, 1); return true; }
                    foreach (var key in new[] { AEDV02Key.ChaseSpeed, AEDV02Key.DetectionAcquireSeconds,
                        AEDV02Key.PostChaseCooldownSeconds, AEDV02Key.HearingMultiplier,
                        AEDV02Key.SearchSeconds, AEDV02Key.SpecialCooldownSeconds })
                    {
                        double current = previous.Get(key);
                        var tiers = AEDV02Plan.AllowedValues(key);
                        var increase = tiers.Where(tier => AEDV02Plan.IsAdverse(key, current, tier))
                            .OrderBy(tier => Math.Abs(tier - current)).Take(1);
                        foreach (var tier in increase.Where(tier => V02TierAllowed(key, tier)))
                        { next = previous.With(key, tier); return true; }
                    }
                }
                if (source.zone is 1 or 2 && source.increaseAxes.Contains("Minion"))
                {
                    var key = source.zone == 1 ? AEDV02Key.Zone1MinionCap : AEDV02Key.Zone2MinionCap;
                    var tier = previous.Get(key) + 1;
                    if (V02TierAllowed(key, tier)) { next = previous.With(key, tier); return true; }
                }
            }
            var nextDetection = previous.Get(AEDV02Key.DetectionAcquireSeconds) > 1.25 ? 1.25 : 1;
            if (source.increaseAxes.Contains("Stalker") && previous.PositiveTokens(initial, HasAutomaticBalance) == 0 &&
                previous.Get(AEDV02Key.DetectionAcquireSeconds) >= 1.25 && V02TierAllowed(AEDV02Key.DetectionAcquireSeconds, nextDetection))
            { next = previous.With(AEDV02Key.DetectionAcquireSeconds, nextDetection); return true; }
            if (!resourceAccessUnknown && AEDV02PilotOpportunities.HasResourceManagementHistory(source.increaseAxes) && previous.PositiveTokens(initial, HasAutomaticBalance) == 0 && supply != null)
            {
                int reduced = (int)previous.Get(AEDV02Key.OptionalToolBudget) - 1;
                if ((HasAutomaticBalance || reduced >= 0) && V02TierAllowed(AEDV02Key.OptionalToolBudget, reduced) &&
                    EchoProtocol.TeamTools.TeamToolWorldSpawn.CanSetV02SupplyBudget(_bootstrap.Runner, MatchId, reduced))
                { next = previous.With(AEDV02Key.OptionalToolBudget, reduced); return true; }
                if (placementZone == source.zone + 1 && placementZone <= 3 &&
                    source.resourceNeeds?.Any(x => !x.downed) == true && supply.Reservations.Any(x => x.Zone == placementZone) &&
                    grade > -1 && V02TierAllowed(AEDV02Key.ResourceGrade, grade - 1) &&
                    state.PreviewV02ResourceGrade((int)grade - 1, out _))
                { next = previous.With(AEDV02Key.ResourceGrade, grade - 1); return true; }
            }
            return false;
        }

        private bool TryProposeEvidenceRelief(NetworkMatchState state, AEDV02SourceResultDto source,
            AEDV02Plan previous, int revision, bool resourceAccessUnknown, int placementZone, out AEDV02Plan next)
        {
            next = null;
            var opportunities = source.resolvedOpportunities?.Select(x => x?.ToModel()).Where(x => x != null).ToArray() ?? Array.Empty<AEDV02ResolvedOpportunity>();
            var evidence = new Dictionary<AEDV02Key, double>();
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && AED_V02_PILOT_HARNESS) || (UNITY_STANDALONE_WIN && !DEVELOPMENT_BUILD)
            _v02HudEligibilitySource = source.fingerprint;
#endif
            double threshold = _v02Configuration?.reliefThreshold ?? .65;
            var supply = _bootstrap?.Runner != null
                ? EchoProtocol.TeamTools.TeamToolWorldSpawn.ReadV02Supply(_bootstrap.Runner, MatchId) : null;
            foreach (AEDV02Key key in Enum.GetValues(typeof(AEDV02Key)))
            {
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && AED_V02_PILOT_HARNESS) || (UNITY_STANDALONE_WIN && !DEVELOPMENT_BUILD)
                HudEligibility(key, "HOLD_ACTION_PREREQUISITE");
#endif
                if (!AEDV02PilotOpportunities.TryGetReliefTier(key, previous.Get(key), out var tier))
                {
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && AED_V02_PILOT_HARNESS) || (UNITY_STANDALONE_WIN && !DEVELOPMENT_BUILD)
                    HudEligibility(key, "HOLD_NO_NEXT_RELIEF_TIER");
#endif
                    continue;
                }
                if (!V02TierAllowed(key, tier))
                {
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && AED_V02_PILOT_HARNESS) || (UNITY_STANDALONE_WIN && !DEVELOPMENT_BUILD)
                    HudEligibility(key, "HOLD_COMPATIBILITY_OR_CONFIG_TIER");
#endif
                    continue;
                }
                int channel = (int)AEDV02PilotPolicy.ReliefChannel(key);
                if (channel == (int)AEDV02PressureChannel.Resource && resourceAccessUnknown) continue;
                if (key == AEDV02Key.CabinetAmbushEnabled &&
                    (!HasAutomaticBalance || source.zone is not (1 or 2) || !previous.ReservesCabinetBudget(source.zone))) continue;
                if (key == AEDV02Key.Zone1MinionCap && source.zone != 1 ||
                    key == AEDV02Key.Zone2MinionCap && source.zone != 2 ||
                    key == AEDV02Key.Zone3AdaptiveMinionCap && source.zone != 3) continue;
                if (key == AEDV02Key.OptionalToolBudget &&
                    (!HasAutomaticBalance || source.resourceNeeds == null || source.resourceNeeds.Length == 0 || _bootstrap?.Runner == null ||
                     !EchoProtocol.TeamTools.TeamToolWorldSpawn.CanSetV02SupplyBudget(_bootstrap.Runner, MatchId, (int)tier))) continue;
                if (key == AEDV02Key.ResourceGrade &&
                    (placementZone != source.zone + 1 || placementZone > 3 ||
                     source.resourceNeeds?.Any(x => !x.downed) != true || _bootstrap?.Runner == null || state == null ||
                     !ResourceGradeEmergencySatisfied((int)tier, source) ||
                     supply?.Reservations.Any(x => x.Zone == placementZone) != true ||
                     !state.PreviewV02ResourceGrade((int)tier, out _))) continue;

                double strongest = 0;
                foreach (var player in source.players)
                {
                    if (!Guid.TryParse(player.userId, out var evidenceUser) ||
                        !AEDV02PilotPolicy.ReliefEvidenceAvailable(opportunities, key, evidenceUser)) continue;
                    if (player.components == null || player.components.Length != 5 || player.components.Any(x => !AEDV02PilotPolicy.Finite(x) || x < 0 || x > 1) ||
                        !AEDV02PilotPolicy.Finite(player.score) || player.score < 0 || player.score > 1 || player.components[channel] <= 0) continue;
                    bool causal = AEDV02PilotOpportunities.HasCausalRelief(opportunities, key,
                        Guid.TryParse(player.userId, out var user) ? user : Guid.Empty) ||

                        channel == (int)AEDV02PressureChannel.Resource && source.resourceNeeds?.Any(x => x.userId == player.userId) == true;
                    bool scoreEligible = source.pressureComplete && player.score >= threshold ||
                        V02ResourceAccessIsOnlyMissingEvidence(source) && channel != (int)AEDV02PressureChannel.Resource && player.score >= threshold;
                    if (!causal && !scoreEligible) continue;
                    strongest = Math.Max(strongest, player.components[channel] + (causal ? 1 : 0));
                }
                if (strongest > 0) evidence[key] = strongest;
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && AED_V02_PILOT_HARNESS) || (UNITY_STANDALONE_WIN && !DEVELOPMENT_BUILD)
                HudEligibility(key, strongest > 0 ? "ELIGIBLE next tier " + tier : "HOLD_RELIEF_CAUSE_UNVERIFIED_OR_CONSUMED");
#endif
            }
            var selected = AEDV02PilotPolicy.SelectCausalReliefKey(evidence, revision, opportunities);
            if (!selected.HasValue || !AEDV02PilotOpportunities.TryGetReliefTier(selected.Value, previous.Get(selected.Value), out var selectedTier)) return false;
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && AED_V02_PILOT_HARNESS) || (UNITY_STANDALONE_WIN && !DEVELOPMENT_BUILD)
            RecordV02HudSelection(selected.Value, opportunities, source);
#endif
            next = previous.With(selected.Value, selectedTier);
            return true;
        }

        private static bool ResourceGradeEmergencySatisfied(int targetGrade, AEDV02SourceResultDto source) =>
            targetGrade != 3 || source.recentDownUsers?.Length > 0 || source.players.Any(x => x.score >= .85);

        private static bool ValidReliefPressureSource(AEDV02SourceResultDto source)
        {
            if (source.players.Length == 0 || source.pressureComplete && source.missingChannels?.Length > 0) return false;
            if (!source.pressureComplete && (source.missingChannels == null || source.missingChannels.Length == 0 ||
                source.missingChannels.Distinct(StringComparer.Ordinal).Count() != source.missingChannels.Length ||
                source.missingChannels.Any(x => x is not ("ResourceAccess" or "MinimumObservation" or "ResourceNeedOutsideRevive" or "ObjectiveThreatInterruption" or "MinionDeaths")))) return false;
            return source.players.All(x => x != null && Guid.TryParse(x.userId, out var user) && user != Guid.Empty &&
                AEDV02PilotPolicy.Finite(x.score) && x.score is >= 0 and <= 1 && x.components is { Length: 5 } &&
                x.components.All(value => AEDV02PilotPolicy.Finite(value) && value is >= 0 and <= 1));
        }

        private bool AttachV02Placement(NetworkMatchState state, AEDV02Plan previous, AEDV02Plan next, AEDV02DecisionRequestDto request)
        {
            if (previous.Get(AEDV02Key.ResourceGrade) == next.Get(AEDV02Key.ResourceGrade)) return true;
            if (!state.PreviewV02ResourceGrade((int)next.Get(AEDV02Key.ResourceGrade), out var proof)) return false;
            request.proposedReservations = proof; return true;
        }
        private bool TryBuildV02SupportRequest(NetworkMatchState state, out AEDV02DecisionRequestDto request)
        {
            request = null;
            if (state.IsAutomaticSoloMatch) return false;
            var source = LastVerifiedV02Source;
            if (V02CaptureExclusion != "NONE" || source?.resourceNeeds == null || source.fingerprint == _v02EvaluatedSource ||
                !AEDv2Authority.TryGetV02(MatchId, out var plan, out var revision) || source.planRevision != revision || source.planFingerprint != plan.Fingerprint() ||
                source.rosterIdentity != AEDv2RosterIdentity || !V02SourceWithinAge(source.sourceEndedAtUtc, DateTime.UtcNow)) return false;
            foreach (var need in source.resourceNeeds.OrderByDescending(x => x.downed).ThenBy(x => x.userId, StringComparer.Ordinal))
            {
                if (need.downed ? source.emergencySupportRemaining < 1 || !source.supportSafeWindow : source.ordinarySupportRemaining < 1 || !source.safeWindow) continue;
                if (!need.downed && DateTime.TryParse(source.nextOrdinarySupportAtUtc, out var nextSupport) && DateTime.UtcNow < nextSupport.ToUniversalTime()) continue;
                if (!state.PreviewV02Support(need, source.zone, out var action)) continue;
                request = BuildV02Request(plan, plan, revision, AEDV02DecisionPoint.SAFE_WINDOW, ++_v02WindowSequence, source.phaseName, source, source.sceneManifestFingerprint);
                request.support = action; return true;
            }
            return false;
        }

        private bool V02SourceWithinAge(string endedAtUtc, DateTime nowUtc) =>
            DateTime.TryParse(endedAtUtc, out var ended) &&
            nowUtc - ended.ToUniversalTime() <= TimeSpan.FromSeconds(V02EvidenceMaxAge);

        private void TickV02Coordinator(NetworkMatchState state)
        {
            if (!HasStateAuthority || state == null) return;
            RetryV02Aborts();
            if (_v02PendingApproval != null && _v02CommitSource != null &&
                _bootstrap.Runner.Tick.Raw - _v02CommitSource.AppliedTick > _bootstrap.Runner.TickRate * 60)
            {
                if (!_v02ReceiptBusy && Time.unscaledTime >= _v02NextReceiptAt)
                {
                    if (state.IsEnded)
                    {
                        QueueV02Abort(MatchId, _v02PendingRequest);
                        ClearV02PendingDecision();
                    }
                    else ReconcileV02RevisionAsync(state);
                }
                return;
            }
            if (state.IsEnded && _v02PendingApproval != null && _v02Receipt == null)
            {
                QueueV02Abort(MatchId, _v02PendingRequest);
                ClearV02PendingDecision();
            }
            if (state.IsEnded) { if (_v02Receipt != null) TickV02Receipt(state); return; }
            if (_v02PendingApproval != null) { TickV02Receipt(state); return; }
            if (!V02GameplayActive || _v02DecisionBusy || _v02SourcePolling || BackendAdaptiveInputSnapshotProvider.Current == null) return;
            if (TryBuildV02SupportRequest(state, out var supportRequest))
            { _v02EvaluatedSource = supportRequest.sourceFingerprint; ApplyV02DecisionAsync(state, supportRequest, null); return; }
            if (
                !state.IsV02SafeWindow() || !TryProposeV02(state, 0, out var previous, out var next, out var revision, out var source) ||
                source.fingerprint == _v02EvaluatedSource) return;
            _v02EvaluatedSource = source.fingerprint;
            var request = BuildV02Request(previous, next, revision, AEDV02DecisionPoint.SAFE_WINDOW, ++_v02WindowSequence,
                source.phaseName, source, source.sceneManifestFingerprint);
            if (!AttachV02Placement(state, previous, next, request)) return;
            ApplyV02DecisionAsync(state, request, null);
        }

        private async void ReconcileV02RevisionAsync(NetworkMatchState state)
        {
            _v02ReceiptBusy = true;
            _v02NextReceiptAt = Time.unscaledTime + 2f;
            var match = MatchId;
            int generation = _v02CoordinatorGeneration;
            var approval = _v02PendingApproval;
            try
            {
                // The receipt deadline has expired. Let the backend classify the recorded commit as
                // FAILED_EFFECT when it has proof, or ABORTED when it does not.
                var api = new AEDV02ApiService(AuthRuntime.EnsureExists().Client);
                var aborted = await api.Abort(match, Guid.Parse(approval.decisionId));
                if (!IsCurrentV02Reconciliation(state, match, generation)) return;
                var message = aborted?.Data?.message ?? aborted?.Message;
                if (!(aborted?.IsSuccess == true && aborted.Data?.success == true) &&
                    message != "AED_V02_APPLIED_CANNOT_ABORT")
                {
                    V02Log("RECONCILIATION_PENDING", message ?? "HOLD_BACKEND_UNAVAILABLE", approval);
                    return;
                }

                var response = await api.ConfirmedRevision(match, reconcile: true);
                if (!IsCurrentV02Reconciliation(state, match, generation)) return;
                var head = response?.Data?.data?.revision;
                if (!IsSuccessful(response) || head == null)
                {
                    V02Log("RECONCILIATION_PENDING", "HOLD_BACKEND_REVISION_UNAVAILABLE", approval);
                    return;
                }

                bool samePlan = state.TryReadV02Plan(match, out var current, out int revision) &&
                    revision == head.planRevision && current.Fingerprint() == head.planFingerprint;
                if (!samePlan && (!state.IsV02SafeWindow() || !state.RestoreConfirmedAutomaticV02(this, head, reconcile: true)))
                {
                    V02Log("RECONCILIATION_PENDING", "HOLD_REVISION_RESTORE", head);
                    return;
                }

                if (head.applyStatus == "APPLIED")
                    V02Log("APPLY_RECEIPT", head.reasonCode, head);
                V02Log("REVISION_RECONCILED", head.applyStatus, head);
                ClearV02PendingDecision(head.applyStatus == "APPLIED" && head.decisionId == approval.decisionId);
                _v02EvaluatedSource = null;
                _v02NextWorldTick = 0;
                _v02NextSourcePollTick = 0;
                HoldV02Source("HOLD_REVISION_RECONCILED", true);
            }
            catch (Exception ex)
            {
                if (IsCurrentV02Reconciliation(state, match, generation))
                    V02Log("RECONCILIATION_PENDING", ex.GetType().Name, approval);
            }
            finally
            {
                if (generation == _v02CoordinatorGeneration) _v02ReceiptBusy = false;
            }
        }

        private bool IsCurrentV02Reconciliation(NetworkMatchState state, Guid match, int generation) =>
            generation == _v02CoordinatorGeneration && MatchId == match && HasStateAuthority &&
            state != null && state == NetworkMatchState.Instance && !state.IsEnded;

        private void ClearV02PendingDecision(bool applied = false)
        {
            if (!applied && _v02PendingChangedKeys.Contains(AEDV02Key.Zone3AdaptiveMinionCap)) V02Zone3SpawnEntitled = false;
            _v02PendingRequest = null;
            _v02PendingApproval = null;
            _v02Receipt = null;
            _v02CommitSource = null;
        }

        public bool BeginV02Boundary(NetworkMatchState state, string targetPhase, Action continueTransition)
        {
            if (!V02GameplayActive || BackendAdaptiveInputSnapshotProvider.Current == null) return false;
            if (_v02DecisionBusy || _v02PendingApproval != null || !state.IsV02SafeWindow() ||
                !TryProposeV02(state, AEDV02PhaseMap.LogicalPhase(targetPhase), out var previous, out var next, out var revision, out var source)) return false;
            var request = BuildV02Request(previous, next, revision, AEDV02DecisionPoint.PHASE_BOUNDARY, 0,
                targetPhase, source, source.sceneManifestFingerprint);
            if (!AttachV02Placement(state, previous, next, request)) return false;
            ApplyV02DecisionAsync(state, request, continueTransition); return true;
        }

        private async void ApplyV02DecisionAsync(NetworkMatchState state, AEDV02DecisionRequestDto request, Action continueTransition)
        {
            V02Log("PROPOSED", "AWAITING_BACKEND_APPROVAL");
            _v02DecisionBusy = true; var match = MatchId; int generation = _v02CoordinatorGeneration;
            try
            {
                var approval = await RequestV02ApprovalAsync(match, request);
                AEDv2Authority.TryGetV02(match, out var previous, out _);
                string reason = generation != _v02CoordinatorGeneration ? "ABORT_COORDINATOR_CHANGED" :
                    MatchId != match ? "ABORT_MATCH_CHANGED" : !V02GameplayActive ? "HOLD_GAMEPLAY_INACTIVE" :
                    state == null ? "HOLD_NO_MATCH_STATE" : approval?.approvalStatus != "APPROVED" ?
                    approval?.reasonCode ?? "HOLD_BACKEND_APPROVAL_MISSING" : string.Empty;
                if (reason.Length != 0 || !state.TryCommitV02Authoritative(request, approval, out reason))
                { V02Log("HOST_COMMIT_REJECTED", reason, approval); QueueV02Abort(match, request); return; }
                AwaitV02Consumer(request, approval, previous ?? AEDV02Plan.Normal());
            }
            finally
            {
                if (generation == _v02CoordinatorGeneration)
                { _v02DecisionBusy = false; continueTransition?.Invoke(); }
            }
        }

        private void AwaitV02Consumer(AEDV02DecisionRequestDto request, AEDV02DecisionResultDto approval, AEDV02Plan previous)
        {
            V02Log("HOST_COMMITTED", "AWAITING_CONSUMER_READBACK", approval);
            _v02PendingRequest = request; _v02PendingApproval = approval; _v02Receipt = null; _v02NextReceiptAt = 0;
            var plan = new AEDV02Plan(approval.planValues);
            bool solo = NetworkMatchState.Instance?.IsAutomaticSoloMatch == true;
            _v02PendingChangedKeys = Enum.GetValues(typeof(AEDV02Key)).Cast<AEDV02Key>()
                .Where(x => plan.Get(x) != previous.Get(x) && (!solo || x != AEDV02Key.OptionalToolBudget)).ToArray();
            if (_v02PendingChangedKeys.Contains(AEDV02Key.Zone3AdaptiveMinionCap)) V02Zone3SpawnEntitled = plan.Get(AEDV02Key.Zone3AdaptiveMinionCap) == 1;
            _v02CommitSource = new AEDV02PlanCommitSource { DecisionId = Guid.Parse(approval.decisionId), PlanRevision = approval.planRevision,
                PlanFingerprint = plan.Fingerprint(), ActionFingerprint = approval.actionFingerprint ?? string.Empty, AppliedTick = _bootstrap.Runner.Tick.Raw };
            _v02CommittedAtUtc = DateTime.UtcNow; _v02CommitPhase = _currentTelemetryPhase; _v02CommitEnqueued = false;
            EmitV02CommittedState();
        }
        private bool EmitV02CommittedState()
        {
            if (_v02CommitEnqueued) return true;
            if (_v02CommitSource == null || !_telemetryMatchActive || _telemetry.Phase8LifecycleAdapter == null) return false;
            // Pre-match commits may happen during scene startup, before MATCH_STARTED is buffered.
            // Keep the original simulation tick but publish inside the telemetry match timeline.
            var occurredAt = _v02CommittedAtUtc < _matchStartedAtUtc ? _matchStartedAtUtc : _v02CommittedAtUtc;
            _v02CommitEnqueued = _telemetry.Phase8LifecycleAdapter.EmitAEDV02Commit("v02:commit:" + _v02CommitSource.DecisionId,
                occurredAt, _v02CommitPhase, AEDV02SourceJson.Commit(_v02CommitSource), out _, out var failure);
            if (!_v02CommitEnqueued) WaitForV02Evidence($"COMMIT_BUFFER_{failure}");
            if (_v02CommitEnqueued) _telemetry.TryFlushNow();
            return _v02CommitEnqueued;
        }

        private void WaitForV02Evidence(string reason)
        {
            _v02NextReceiptAt = Time.unscaledTime + 2f;
            V02Log("RECEIPT_EVIDENCE_PENDING", reason, _v02PendingApproval);
        }

        private void TickV02Receipt(NetworkMatchState state)
        {
            if (_v02ReceiptBusy || Time.unscaledTime < _v02NextReceiptAt || !HasStateAuthority || _bootstrap?.Runner == null) return;
            if (_v02Receipt == null && !_telemetryMatchActive)
            { WaitForV02Evidence("MATCH_TELEMETRY_NOT_STARTED"); return; }
            if (state.AEDV02PlanRevision != _v02PendingApproval.planRevision)
            { WaitForV02Evidence("HOST_REVISION_NOT_VISIBLE"); return; }
            if (_v02Receipt == null)
            {
                if (_telemetry.Phase8LifecycleAdapter == null)
                { WaitForV02Evidence("LIFECYCLE_ADAPTER_NOT_READY"); return; }
                if (!EmitV02CommittedState()) return;
                var plan = new AEDV02Plan(_v02PendingApproval.planValues);
                var changed = _v02PendingChangedKeys;
                string consumer = "AEDPolicyEnvelope"; var key = AEDV02Key.CabinetAmbushEnabled; double value = plan.Get(key);
                var ids = Array.Empty<string>();
                string effectKey = null;
                if (!state.IsAutomaticSoloMatch && _v02PendingRequest.decisionPoint == "PRE_MATCH" && (HasAutomaticBalance || plan.Get(AEDV02Key.OptionalToolBudget) > 0))
                {
                    var supply = EchoProtocol.TeamTools.TeamToolWorldSpawn.ReadV02Supply(_bootstrap.Runner, MatchId);
                    if (supply == null || !supply.IsValid() || supply.InitialOptionalBudget != (HasAutomaticBalance ? 3 : plan.Get(AEDV02Key.OptionalToolBudget)) ||
                        supply.OptionalBudget != V02EffectiveValue(plan, AEDV02Key.OptionalToolBudget) || !supply.SpawnedZones.Contains(1))
                    {
                        WaitForV02Evidence($"PREMATCH_SUPPLY_NOT_OBSERVED actual={supply?.OptionalBudget} expected={V02EffectiveValue(plan, AEDV02Key.OptionalToolBudget)} valid={supply?.IsValid()}");
                        return;
                    }
                }
                if (_v02PendingRequest.support != null)
                {
                    if (!state.MaterializeV02Support(Guid.Parse(_v02PendingApproval.decisionId), _v02PendingRequest.support, out var instance)) return;
                    consumer = "TeamToolWorldSpawn"; effectKey = "SupportTool"; value = _v02PendingRequest.support.toolId; ids = new[] { instance.ToString() };
                }
                else if (_v02PendingRequest.decisionPoint == "PRE_MATCH" && changed.Length > 1 && changed.Any(x => (int)x < 6))
                {
                    var stalkers = FindObjectsByType<StalkerFusionRuntime>().Where(x => x.Runner == _bootstrap.Runner).ToArray();
                    if (stalkers.Length == 0 || stalkers.Any(x => x.V02AppliedRevision != _v02PendingApproval.planRevision ||
                        Enumerable.Range(0, 6).Any(index => !x.TryReadV02ConsumerValue((AEDV02Key)index, out var observed) ||
                            Math.Abs(observed - V02StalkerValue(plan, (AEDV02Key)index)) >= .0001))) return;
                    ids = stalkers.Select(x => x.Object.Id.ToString()).ToArray();
                }
                else if (changed.Length == 1 && (int)changed[0] < 6)
                {
                    key = changed[0]; consumer = "StalkerFusionRuntime";
                    var stalkers = FindObjectsByType<StalkerFusionRuntime>().Where(x => x.Runner == _bootstrap.Runner).ToArray();
                    if (stalkers.Length == 0 || stalkers.Any(x => x.V02AppliedRevision != _v02PendingApproval.planRevision ||
                        !x.TryReadV02ConsumerValue(key, out var observed) || Math.Abs(observed - V02StalkerValue(plan, key)) > .0001)) return;
                    value = V02StalkerValue(plan, key); ids = stalkers.Select(x => x.Object.Id.ToString()).ToArray();
                }
                else if (changed.Length == 1 && changed[0] is AEDV02Key.Zone1MinionCap or AEDV02Key.Zone2MinionCap or AEDV02Key.Zone3AdaptiveMinionCap)
                {
                    key = changed[0]; consumer = "PlayerSpawner";
                    var spawner = FindAnyObjectByType<PlayerSpawner>();
                    if (spawner == null || !spawner.TryReadV02MinionCap(MatchId, _v02PendingApproval.planRevision, key, out value, out ids) ||
                        Math.Abs(value - V02EffectiveValue(plan, key)) > .000001) return;
                }
                else if (changed.Length == 1 && changed[0] == AEDV02Key.CabinetAmbushEnabled)
                {
                    if (!state.TryReadV02Plan(MatchId, out var envelope, out var observedRevision) ||
                        observedRevision != _v02PendingApproval.planRevision || envelope.Fingerprint() != plan.Fingerprint()) return;
                    key = changed[0]; value = envelope.Get(key);
                }
                else if (changed.Length == 1 && changed[0] == AEDV02Key.OptionalToolBudget)
                {
                    var supply = EchoProtocol.TeamTools.TeamToolWorldSpawn.ReadV02Supply(_bootstrap.Runner, MatchId);
                    if (supply == null || !supply.IsValid() || supply.OptionalBudget != V02EffectiveValue(plan, AEDV02Key.OptionalToolBudget)) return;
                    key = changed[0]; value = supply.OptionalBudget; consumer = "TeamToolWorldSpawn";
                }
                else if (changed.Length == 1 && changed[0] == AEDV02Key.ResourceGrade)
                {
                    var supply = EchoProtocol.TeamTools.TeamToolWorldSpawn.ReadV02Supply(_bootstrap.Runner, MatchId);
                    if (supply == null || supply.ReservationGrade != plan.Get(AEDV02Key.ResourceGrade)) return;
                    key = changed[0]; value = supply.ReservationGrade; consumer = "TeamToolWorldSpawn";
                }
                else if (changed.Length != 0 && !(_v02PendingRequest.decisionPoint == "PRE_MATCH" &&
                    changed.All(x => x is AEDV02Key.OptionalToolBudget or AEDV02Key.CabinetAmbushEnabled))) return;
                var tick = _bootstrap.Runner.Tick.Raw;
                var effect = new AEDV02EffectSource { DecisionId = Guid.Parse(_v02PendingApproval.decisionId), PlanRevision = _v02PendingApproval.planRevision,
                    PlanFingerprint = plan.Fingerprint(), Consumer = consumer, Key = effectKey ?? key.ToString(), ObservedValue = value, ObservedTick = tick, NetworkObjectIds = ids };
                if (!_telemetry.Phase8LifecycleAdapter.EmitAEDV02Effect("v02:effect:" + effect.DecisionId, DateTime.UtcNow, _currentTelemetryPhase,
                    AEDV02SourceJson.Effect(effect), out var emitted, out var failure))
                { WaitForV02Evidence($"EFFECT_BUFFER_{failure}"); return; }
                _v02Receipt = new AEDV02ReceiptDto { receiptId = Guid.NewGuid().ToString("D"), effectEventId = emitted.Id.ToString("D"),
                    planRevision = effect.PlanRevision, planFingerprint = effect.PlanFingerprint, appliedTick = _v02CommitSource.AppliedTick };
                _v02NextWorldTick = 0; TickV02WorldSource(state); _telemetry.TryFlushNow(); _v02NextReceiptAt = Time.unscaledTime + 2; return;
            }
            _v02NextReceiptAt = Time.unscaledTime + 2;
            ConfirmV02ReceiptAsync(MatchId, _v02PendingApproval, _v02Receipt, _v02CoordinatorGeneration);
        }
        private AEDV02Key[] _v02PendingChangedKeys = Array.Empty<AEDV02Key>();

        private async void ConfirmV02ReceiptAsync(Guid match, AEDV02DecisionResultDto approval, AEDV02ReceiptDto receipt, int generation)
        {
            _v02ReceiptBusy = true;
            try
            {
                var response = await new AEDV02ApiService(AuthRuntime.EnsureExists().Client).Applied(match, Guid.Parse(approval.decisionId), receipt);
                if (generation != _v02CoordinatorGeneration || MatchId != match || _v02PendingApproval?.decisionId != approval.decisionId) return;
                if (response?.IsSuccess == true && response.Data?.success == true && response.Data.data?.applyStatus == "APPLIED")
                { V02Log("APPLY_RECEIPT", response.Data.data.reasonCode, response.Data.data); _v02PendingRequest = null; _v02PendingApproval = null; _v02Receipt = null; }
                else V02Log("RECEIPT_PENDING", response?.Data?.message ?? response?.Message ?? "HOLD_BACKEND_UNAVAILABLE", approval);
            }
            catch (Exception ex) { if (generation == _v02CoordinatorGeneration) V02Log("RECEIPT_PENDING", ex.GetType().Name, approval); }
            finally { if (generation == _v02CoordinatorGeneration) _v02ReceiptBusy = false; }
        }

        private void QueueV02Abort(Guid match, AEDV02DecisionRequestDto request)
        {
            if (match != MatchId || request == null || !Guid.TryParse(request.decisionId, out var id)) return;
            _v02Aborts.Add(id);
            if (_v02CommitSource?.DecisionId == id) _v02CommittedAborts.Add(id);
        }
        private bool _v02AbortBusy;
        private int _v02AbortCursor;
        private float _v02NextAbortAt;
        private async void RetryV02Aborts()
        {
            if (_v02AbortBusy || _v02Aborts.Count == 0 || Time.unscaledTime < _v02NextAbortAt) return;
            _v02AbortBusy = true; _v02NextAbortAt = Time.unscaledTime + 2;
            var match = MatchId; int generation = _v02CoordinatorGeneration;
            int index = _v02AbortCursor % _v02Aborts.Count;
            var id = _v02Aborts.ElementAt(index); _v02AbortCursor = (index + 1) % _v02Aborts.Count;
            try
            {
                var response = await new AEDV02ApiService(AuthRuntime.EnsureExists().Client).Abort(match, id, _v02CommittedAborts.Contains(id));
                if (generation == _v02CoordinatorGeneration && response?.IsSuccess == true && response.Data?.success == true)
                { _v02Aborts.Remove(id); _v02CommittedAborts.Remove(id); }
            }
            catch (Exception ex) { if (generation == _v02CoordinatorGeneration) V02Log("ABORT_PENDING", ex.GetType().Name); }
            finally { if (generation == _v02CoordinatorGeneration) _v02AbortBusy = false; }
        }
        private void ResetV02Coordinator()
        {
            _v02Configuration = null;
            V02DecisionsFrozen = false;
            _v02CoordinatorGeneration++; _v02StagedRequest = null; _v02StagedApproval = null; _v02PendingRequest = null;
            _v02PendingApproval = null; _v02Receipt = null; _v02DecisionBusy = false; _v02ReceiptBusy = false;
            _v02EvaluatedSource = null; _v02WindowSequence = 0; _v02Aborts.Clear(); _v02CommittedAborts.Clear(); _v02AbortBusy = false;
            _v02NextAbortAt = 0; _v02NextReceiptAt = 0; _v02PendingChangedKeys = Array.Empty<AEDV02Key>();
            _v02AbortCursor = 0;
            _v02CommitSource = null; _v02CommitEnqueued = false; _v02CommittedAtUtc = default; _v02CommitPhase = null;
            V02Zone3SpawnEntitled = false;
        }
        private void V02Log(string stage, string reason, AEDV02DecisionResultDto decision = null)
        {
#if UNITY_EDITOR || (DEVELOPMENT_BUILD && AED_V02_PILOT_HARNESS) || (UNITY_STANDALONE_WIN && !DEVELOPMENT_BUILD)
            RecordV02DebugDecision(stage, reason, decision);
#endif
            Debug.Log($"[AED_V02][{stage}] match={MatchId:D} decision={decision?.decisionId ?? "none"} revision={decision?.planRevision ?? 0} fingerprint={decision?.planFingerprint ?? "none"} phase={decision?.phaseOrdinal ?? 0} point={decision?.decisionPoint ?? "none"} window={decision?.windowId ?? "none"} roster={decision?.rosterIdentity ?? "none"} policy={AEDV02PilotPolicy.Version} reason={reason}");
        }
    }
}
