using Fusion;
using UnityEngine;
using EchoProtocol.Networking.Authority;

namespace EchoProtocol.Networking
{
    public sealed partial class NetworkMatchState
    {
        [Networked] public NetworkBool FloodedEscortPoseReady { get; private set; }
        [Networked] public NetworkBool FloodedEscortArrived { get; private set; }
        [Networked] public int FloodedRouteIndex { get; private set; }
        [Networked] public NetworkBool FloodedEscortMoving { get; private set; }
        [Networked] public NetworkBool FloodedDebugFastEscort { get; private set; }
        [Networked] public float FloodedEscortSpeed { get; private set; }
        private TickTimer _floodedChargeLease;

#if UNITY_EDITOR || DEVELOPMENT_BUILD || UNITY_STANDALONE_WIN
        public void RequestDebugToggleEscortSpeed()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var actor)) TryDebugToggleEscortSpeed(actor);
            }
            else RpcDebugToggleEscortSpeed();
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcDebugToggleEscortSpeed(RpcInfo info = default) => TryDebugToggleEscortSpeed(info.Source);

        private void TryDebugToggleEscortSpeed(PlayerRef actor)
        {
            if (!Object.HasStateAuthority || IsEnded || !TryResolveActivePlayer(actor, out var life)) return;
            if (FloodedMapMission.Instance != null)
            {
                if (life.DebugGodMode) ToggleDebugFloodedEscortSpeed(actor);
            }
            else FindAnyObjectByType<Zone3ConvoyController>()?.ToggleDebugFastConvoy(actor);
        }

        private bool ToggleDebugFloodedEscortSpeed(PlayerRef actor)
        {
#if UNITY_STANDALONE_WIN && !UNITY_EDITOR && !DEVELOPMENT_BUILD
            var authority = MatchAuthorityRuntime.Instance;
            if (authority?.CanUseReleaseMatchCheats != true) return false;
            authority.MarkPhase8DebugEvidenceInvalid(actor, "DEBUG_FAST_CONVOY");
#endif
            FloodedDebugFastEscort = !FloodedDebugFastEscort;
            EchoProtocol.UI.GameUIFeedback.Instance.Toast(EchoProtocol.Settings.GameLanguage.Choose(
                FloodedDebugFastEscort ? "Tốc độ đĩa bay thử nghiệm ×20" : "Tốc độ đĩa bay bình thường ×5",
                FloodedDebugFastEscort ? "Test escort speed ×20" : "Normal escort speed ×5"));
            return true;
        }
#endif

        public void RequestFloodedExit()
        {
            if (!HasValidNetworkObject()) return;
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var actor)) TryFloodedExit(actor);
            }
            else RpcFloodedExit();
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcFloodedExit(RpcInfo info = default) => TryFloodedExit(info.Source);

        private void TryFloodedExit(PlayerRef actor)
        {
            var map = FloodedMapMission.Instance;
            if (!Object.HasStateAuthority || IsEnded || !map || !map.ExitTarget || !map.ExitTarget.isActiveAndEnabled
                || !FloodedEscortArrived
                || (CurrentPhase != NetworkMatchPhase.Zone3PushFrigate && CurrentPhase != NetworkMatchPhase.Escape)
                || !TryResolveActivePlayer(actor, out var life)
                || !TryValidateZone2Requester(actor, map.ExitTarget.BoardingVolume, 3f)) return;
            if (CurrentPhase == NetworkMatchPhase.Zone3PushFrigate)
            {
                // Adaptive boundaries may complete asynchronously. Validate this actor
                // again after Escape actually starts before committing their escape.
                TryAdvancePhase(NetworkMatchPhase.Zone3PushFrigate, NetworkMatchPhase.Escape,
                    "MAP2_ESCORT", () => TryFloodedExit(actor));
                return;
            }
            StartEscapeDeadlineIfNeededAuthoritative("MAP2_EXIT");
            LastActor = actor;
            if (!life.TryEscape()) return;
            MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(actor);
            CountFinalPlayers(out var escaped, out _, out _, out _, out var remaining);
            if (escaped > 0 && remaining == 0)
                TryEndMatch(NetworkMatchResult.Win, NetworkMatchEndReason.PlayerEscaped, actor);
        }

        public void RequestFloodedCharge(bool holding)
        {
            if (Object.HasStateAuthority)
            {
                if (TryGetLocalRequester(out var actor)) SetFloodedCharge(actor, holding);
            }
            else RpcFloodedCharge(holding);
        }

        [Rpc(RpcSources.All, RpcTargets.StateAuthority)]
        private void RpcFloodedCharge(bool holding, RpcInfo info = default) => SetFloodedCharge(info.Source, holding);

        private void SetFloodedCharge(PlayerRef actor, bool holding)
        {
            var map = FloodedMapMission.Instance;
            if (!Object.HasStateAuthority || IsEnded || !map || CurrentPhase != NetworkMatchPhase.Zone3FindFrigate) return;
            if (!holding)
            {
                if (Zone3ChargeOperator == actor) Zone3ChargeOperator = PlayerRef.None;
                return;
            }
            if ((!Zone3ChargeOperator.IsNone && Zone3ChargeOperator != actor)
                || !TryResolveActivePlayer(actor, out var life)
                || !TryGetInteractionDistanceSquared(map.ChargeTarget, life.transform.position, out var distance)
                || distance > 16f) return;
            Zone3ChargeOperator = actor;
            Zone3ChargeDurationSeconds = map.ChargeSeconds;
            _floodedChargeLease = TickTimer.CreateFromSeconds(Runner, .75f);
        }

        private void TickFloodedMission()
        {
            var map = FloodedMapMission.Instance;
            if (!map || !map.Escort || !map.Destination) return;
            FloodedEscortMoving = false;
            if (!FloodedEscortPoseReady)
            {
                Zone3FrigatePosition = map.Escort.position;
                Zone3FrigateRotation = map.Escort.rotation;
                FloodedEscortPoseReady = true;
                FloodedRouteIndex = 0;
            }
            if (CurrentPhase == NetworkMatchPhase.Zone3FindFrigate)
            {
                if (Zone3ChargeOperator.IsRealPlayer
                    && (_floodedChargeLease.ExpiredOrNotRunning(Runner)
                        || !TryResolveActivePlayer(Zone3ChargeOperator, out var charger)
                        || !TryGetInteractionDistanceSquared(map.ChargeTarget, charger.transform.position, out var distance)
                        || distance > 16f))
                    Zone3ChargeOperator = PlayerRef.None;
                Zone3ChargeAccumulatedSeconds = Mathf.Clamp(Zone3ChargeAccumulatedSeconds
                    + Runner.DeltaTime * (Zone3ChargeOperator.IsRealPlayer ? 1f : -.2f), 0f, map.ChargeSeconds);
                if (Zone3ChargeAccumulatedSeconds >= map.ChargeSeconds)
                {
                    var actor = Zone3ChargeOperator;
                    TryAdvancePhase(NetworkMatchPhase.Zone3FindFrigate, NetworkMatchPhase.Zone3PushFrigate, "MAP2_ESCORT_CHARGED", () =>
                    {
                        if (actor.IsRealPlayer) MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(actor);
                        Zone3ChargeOperator = PlayerRef.None;
                        _floodedChargeLease = TickTimer.None;
                    });
                }
                return;
            }
            if (CurrentPhase != NetworkMatchPhase.Zone3PushFrigate) return;
            if (FloodedEscortArrived) return;
            int escorts = 0;
            foreach (var player in Runner.ActivePlayers)
                if (TryResolveActivePlayer(player, out var life)
                    && (FloodedDebugFastEscort || new Vector2(life.transform.position.x - Zone3FrigatePosition.x,
                        life.transform.position.z - Zone3FrigatePosition.z).sqrMagnitude <= map.EscortRadius * map.EscortRadius))
                { escorts++; }
            FloodedEscortSpeed = Zone3ConvoyController.AdvanceEscortSpeed(FloodedEscortSpeed, escorts,
                map.Speed, .7f, 2.2f, 3.5f, FloodedDebugFastEscort, Runner.DeltaTime);
            var route = map.Route;
            if (route == null || route.Length == 0) return;
            if (FloodedRouteIndex < route.Length)
            {
                if (FloodedEscortSpeed <= .001f) return;
                var point = route[FloodedRouteIndex];
                if (!point) return;
                var delta = point.position - Zone3FrigatePosition;
                FloodedEscortMoving = delta.sqrMagnitude > .0001f && FloodedEscortSpeed > .001f;
                Zone3FrigatePosition = Vector3.MoveTowards(Zone3FrigatePosition, point.position, FloodedEscortSpeed * Runner.DeltaTime);
                var horizontal = new Vector3(delta.x, 0f, delta.z);
                if (horizontal.sqrMagnitude > .001f)
                    Zone3FrigateRotation = Quaternion.RotateTowards(Zone3FrigateRotation, Quaternion.LookRotation(horizontal), 45f * Runner.DeltaTime);
                if ((Zone3FrigatePosition - point.position).sqrMagnitude <= .04f) FloodedRouteIndex++;
            }
            if (FloodedRouteIndex < route.Length) return;
            FloodedEscortArrived = map.IsEscortInDock(Zone3FrigatePosition);
            FloodedEscortMoving = false;
        }
    }
}
