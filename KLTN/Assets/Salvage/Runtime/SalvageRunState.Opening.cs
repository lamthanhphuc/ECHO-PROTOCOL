using System.Linq;
using EchoProtocol.Cinematics;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Loading;
using Fusion;

namespace EchoProtocol.Salvage
{
    public sealed partial class SalvageRunState
    {
        // Session presentation only. Checkpoints never serialize these fields.
        [Networked] public NetworkBool HasFreshOpening { get; private set; }
        [Networked] public OpeningCutsceneState OpeningState { get; private set; }
        [Networked] public int OpeningStartTick { get; private set; }
        [Networked] private TickTimer OpeningDeadline { get; set; }
        [Networked] private NetworkBool OpeningSkipScheduled { get; set; }
        [Networked, Capacity(SalvageLedger.CrewCapacity)] private NetworkArray<PlayerRef> OpeningVotes => default;

        public bool IsOpeningBlocked => Phase == SalvagePhase.Base
            && !OpeningCutsceneRules.GameplayReleased(HasFreshOpening, OpeningState);
        public bool OpeningStarted => OpeningState == OpeningCutsceneState.Playing
            && Runner.Tick.Raw >= OpeningStartTick;
        public double OpeningElapsed => OpeningCutsceneRules.Elapsed(Runner.Tick.Raw, OpeningStartTick, Runner.TickRate);
        public float OpeningRemaining => OpeningDeadline.RemainingTime(Runner) ?? 0f;
        public int OpeningConnectedPlayers => Runner.ActivePlayers.Count(p => p.IsRealPlayer);
        public int OpeningSkipVotes => OpeningCutsceneRules.CountVotes(
            Runner.ActivePlayers.Where(p => p.IsRealPlayer).Select(p => p.RawEncoded),
            OpeningVotes.Select(p => p.RawEncoded));
        public bool HasOpeningVote(PlayerRef player) => OpeningVotes.Any(vote => vote == player);

        private void ArmFreshOpening()
        {
            var controller = OpeningCutsceneController.FindForScene(Site.gameObject.scene);
            HasFreshOpening = controller != null && controller.isActiveAndEnabled && controller.IsPlayable;
        }

        private void TickFreshOpening()
        {
            if (!IsOpeningBlocked) return;
            if (OpeningState == OpeningCutsceneState.Playing)
            {
                if (OpeningDeadline.ExpiredOrNotRunning(Runner))
                {
                    CompleteFreshOpening();
                    return;
                }
                if (!OpeningSkipScheduled && OpeningConnectedPlayers > 0
                    && OpeningSkipVotes == OpeningConnectedPlayers)
                    ScheduleOpeningFade();
                return;
            }

            var loading = MatchLoadingCoordinator.Instance;
            if (loading != null && loading.IsTrackingRunner(Runner) && !loading.GameplayReadinessReleased) return;
            // Give late acknowledgements a bounded window after the loading barrier releases.
            if (!OpeningDeadline.IsRunning) OpeningDeadline = TickTimer.CreateFromSeconds(Runner, 15f);
            else if (OpeningDeadline.Expired(Runner))
            {
                CompleteFreshOpening();
                return;
            }
            if (!LocalMapReady || !LocalTerminalReady || OpeningConnectedPlayers == 0
                || Runner.ActivePlayers.Any(actor => actor.IsRealPlayer && !IsOpeningParticipant(actor))) return;

            var controller = OpeningCutsceneController.FindForScene(Site.gameObject.scene);
            if (controller == null || !controller.isActiveAndEnabled || !controller.IsPlayable)
            {
                CompleteFreshOpening();
                return;
            }
            OpeningStartTick = Runner.Tick.Raw
                + UnityEngine.Mathf.CeilToInt(OpeningCutsceneRules.StartLeadSeconds * Runner.TickRate);
            OpeningDeadline = TickTimer.CreateFromSeconds(Runner,
                OpeningCutsceneRules.StartLeadSeconds + controller.Definition.Duration);
            OpeningState = OpeningCutsceneState.Playing;
        }

        private bool IsOpeningParticipant(PlayerRef actor)
        {
            int seat = Seat(actor);
            return seat >= 0 && IsConnected(seat)
                && Player(seat) is { } player && player.TryGetComponent<LobbyPlayerState>(out var lobby)
                && lobby.IsGameplayPlayer && lobby.GameplaySpawnReady
                && (Site.RandomMap == null || MapAcknowledgements[seat] == MapRevision);
        }

        public void RequestOpeningSkip() => RPC_OpeningDecision(false);
        public void ReportOpeningUnavailable() => RPC_OpeningDecision(true);

        [Rpc(RpcSources.All, RpcTargets.StateAuthority, HostMode = RpcHostMode.SourceIsHostPlayer)]
        private void RPC_OpeningDecision(bool unavailable, RpcInfo info = default)
        {
            if (!IsOpeningBlocked || OpeningState != OpeningCutsceneState.Playing || OpeningSkipScheduled
                || !IsOpeningParticipant(info.Source)) return;
            if (unavailable)
            {
                ScheduleOpeningFade();
                return;
            }
            if (!OpeningStarted || HasOpeningVote(info.Source)) return;
            for (int i = 0; i < OpeningVotes.Length; i++)
                if (OpeningVotes[i] == PlayerRef.None || !Runner.ActivePlayers.Contains(OpeningVotes[i]))
                {
                    OpeningVotes.Set(i, info.Source);
                    return;
                }
        }

        private void ScheduleOpeningFade()
        {
            OpeningSkipScheduled = true;
            OpeningDeadline = TickTimer.CreateFromSeconds(Runner, OpeningCutsceneRules.FadeSeconds);
        }

        private void CompleteFreshOpening()
        {
            OpeningState = OpeningCutsceneState.Completed;
            OpeningDeadline = TickTimer.None;
        }
    }
}
