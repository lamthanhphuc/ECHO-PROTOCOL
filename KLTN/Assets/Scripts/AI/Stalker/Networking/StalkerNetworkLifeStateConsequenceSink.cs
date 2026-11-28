using EchoProtocol.AI.Common;
using EchoProtocol.AI.Stalker.Special;
using EchoProtocol.Networking;
using Fusion;
using System;
using UnityEngine;

namespace EchoProtocol.AI.Stalker.Networking
{
    /// <summary>Commits Stalker hits through the player Life-State owner on the Fusion Host.</summary>
    public sealed class StalkerNetworkLifeStateConsequenceSink : IPlayerAttackConsequenceSink
    {
        private readonly NetworkRunner _runner;
        private readonly FusionPlayerIdentityRegistry _identityRegistry;
        private readonly Action<StalkerDownedPlayerFact> _onPlayerDowned;
        private readonly Action<PlayerId> _onHitApplied;
        private readonly Transform _attackOrigin;

        public StalkerNetworkLifeStateConsequenceSink(
            NetworkRunner runner,
            FusionPlayerIdentityRegistry identityRegistry,
            Action<StalkerDownedPlayerFact> onPlayerDowned = null,
            Action<PlayerId> onHitApplied = null,
            Transform attackOrigin = null)
        {
            _runner = runner;
            _identityRegistry = identityRegistry;
            _onPlayerDowned = onPlayerDowned;
            _onHitApplied = onHitApplied;
            _attackOrigin = attackOrigin;
        }

        public bool TryApplyStalkerHit(
            StalkerAttackEpisodeId episodeId,
            PlayerId playerId,
            Vector3 authoritativeHitPosition,
            AiSimulationTime resolvedAt)
        {
            // UV cancels a PURGE attack at the authoritative consequence boundary.
            if (AlienHuntMission.Instance != null && NetworkMatchState.Instance != null
                && NetworkMatchState.Instance.PurgeUvContact) return false;
            if (_runner == null || !_runner.IsRunning || !_runner.IsServer
                || _identityRegistry == null
                || !_identityRegistry.TryGetPlayerRef(playerId, out var player)
                || !_runner.TryGetPlayerObject(player, out var playerObject)
                || !playerObject.TryGetComponent<NetworkPlayerLifeState>(out var lifeState))
            {
                return false;
            }

            if (playerObject.TryGetComponent<
                    LobbyPlayerState>(
                    out var lobbyState)
                && lobbyState.IsStabilizerBuffed)
            {
                return false;
            }

            if (playerObject.TryGetComponent<NetworkPlayerMovement>(out var movement)
                && movement.IsHidden)
            {
                return false;
            }

            var hidingController =
                playerObject.GetComponentInChildren<global::PlayerHidingController>(true);

            if (hidingController != null
                && hidingController.IsHidden)
            {
                return false;
            }

            var previousStatus =
                lifeState.Status;

            if (previousStatus !=
                NetworkPlayerLifeStatus.Alive)
            {
                return false;
            }

            var run = EchoProtocol.Salvage.SalvageRunState.Instance;
            bool consequenceApplied = EchoProtocol.Salvage.SalvageSite.IsActive
                ? run != null && _attackOrigin != null && run.TryEnemyHit(lifeState, _attackOrigin.position)
                : lifeState.TryApplyMonsterDown(
                    "STALKER",
                    authoritativeHitPosition);

            if (consequenceApplied)
            {
                _onHitApplied?.Invoke(
                    playerId);
            }

            var transitionedAliveToDowned =
                consequenceApplied
                && previousStatus
                    == NetworkPlayerLifeStatus.Alive
                && lifeState.Status
                    == NetworkPlayerLifeStatus.Downed;

            if (transitionedAliveToDowned)
            {
                _onPlayerDowned?.Invoke(
                    new StalkerDownedPlayerFact(
                        episodeId,
                        playerId,
                        authoritativeHitPosition,
                        resolvedAt));
            }

            return consequenceApplied;
        }
    }
}
