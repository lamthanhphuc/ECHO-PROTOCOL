using EchoProtocol.Networking;
using UnityEngine;
using UnityEngine.AI;
using System.Collections.Generic;
using Fusion;
using EchoProtocol.Salvage;

namespace EchoProtocol.Cinematics
{
    /// <summary>Local observation only. All lifecycle transitions and votes live in NetworkMatchState.</summary>
    public sealed class OpeningCutsceneCoordinator : MonoBehaviour
    {
        public static bool IsGameplayBlocked
        {
            get
            {
                if (SalvageSite.IsActive)
                {
                    var salvage = SalvageRunState.Instance;
                    return salvage != null && salvage.Object != null && salvage.Object.IsValid
                        && salvage.IsOpeningBlocked;
                }
                var match = NetworkMatchState.Instance;
                return match != null && match.Object != null && match.Object.IsValid && !match.IsGameplayReleased;
            }
        }

        private NetworkMatchState _reportedMatch;
        private SalvageRunState _reportedSalvage;
        private readonly Dictionary<NavMeshAgent, bool> _stoppedAgents = new Dictionary<NavMeshAgent, bool>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (FindAnyObjectByType<OpeningCutsceneCoordinator>() != null) return;
            DontDestroyOnLoad(new GameObject("OpeningCutsceneCoordinator", typeof(OpeningCutsceneCoordinator)));
        }

        private void Update()
        {
            if (IsGameplayBlocked)
            {
                foreach (var agent in FindObjectsByType<NavMeshAgent>(FindObjectsInactive.Exclude))
                {
                    var obj = agent.GetComponent<NetworkObject>();
                    if (obj == null || !obj.IsValid || !obj.HasStateAuthority || !agent.isOnNavMesh) continue;
                    if (!_stoppedAgents.ContainsKey(agent)) _stoppedAgents.Add(agent, agent.isStopped);
                    agent.isStopped = true;
                }
            }
            else RestoreNavigation();
            if (SalvageSite.IsActive)
            {
                var salvage = SalvageRunState.Instance;
                if (salvage == null || salvage.Object == null || !salvage.Object.IsValid
                    || salvage.OpeningState != Networking.Loading.OpeningCutsceneState.Playing
                    || !salvage.IsOpeningBlocked || _reportedSalvage == salvage
                    || !salvage.LocalMapReady || NetworkBootstrap.IsHostMigrationReconciliationPending) return;
                var opening = FindAvailableOpening(salvage.Site != null
                    ? salvage.Site.gameObject.scene : UnityEngine.SceneManagement.SceneManager.GetActiveScene());
                if (opening != null) return;
                // Wait until the authority recognizes this client as an opening participant.
                int seat = salvage.Seat(salvage.Runner.LocalPlayer);
                if (seat < 0 || salvage.MapAcknowledgements[seat] != salvage.MapRevision) return;
                _reportedSalvage = salvage;
                salvage.ReportOpeningUnavailable();
                return;
            }
            var match = NetworkMatchState.Instance;
            if (match == null || match.Object == null || !match.Object.IsValid || !match.HasOpeningCutscene
                || match.OpeningState != Networking.Loading.OpeningCutsceneState.Playing
                || NetworkBootstrap.IsHostMigrationReconciliationPending) return;
            if (FindAvailableOpening(match.gameObject.scene) != null) return;
            if (_reportedMatch == match) return;
            _reportedMatch = match;
            match.ReportOpeningUnavailable();
        }

        private static OpeningCutsceneController FindAvailableOpening(UnityEngine.SceneManagement.Scene scene)
        {
            var controller = OpeningCutsceneController.FindForScene(scene);
            return controller != null && controller.IsPlayable && controller.isActiveAndEnabled ? controller : null;
        }

        private void RestoreNavigation()
        {
            foreach (var entry in _stoppedAgents)
                if (entry.Key != null && entry.Key.isActiveAndEnabled && entry.Key.isOnNavMesh) entry.Key.isStopped = entry.Value;
            _stoppedAgents.Clear();
        }

        private void OnDisable() => RestoreNavigation();
    }
}
