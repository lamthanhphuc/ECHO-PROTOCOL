using Fusion;
using UnityEngine;
using UnityEngine.AI;
using EchoProtocol.AI.Stalker.Networking;
using EchoProtocol.Gameplay;
using EchoProtocol.Tools.Scanner;

namespace EchoProtocol.Networking
{
    public static class PurgeFishcatBalance
    {
        private static readonly int[,] NormalCaps = { { 1, 2, 2, 3 }, { 2, 3, 4, 5 }, { 3, 4, 5, 6 }, { 3, 5, 6, 8 } };
        public static int Tier(int burned) => burned >= 8 ? 3 : burned >= 6 ? 2 : burned >= 3 ? 1 : 0;
        public static int Cap(int burned, int partySize, MatchDifficulty difficulty)
        {
            if (burned <= 0) return 0;
            int normal = NormalCaps[Tier(burned), Mathf.Clamp(partySize, 1, 4) - 1];
            float scale = difficulty == MatchDifficulty.Easy ? .75f : difficulty == MatchDifficulty.Hard ? 1.25f : 1f;
            return Mathf.Max(1, Mathf.CeilToInt(normal * scale));
        }
        public static float SpawnCooldown(int burned) => Tier(burned) == 3 ? 14f : Tier(burned) == 2 ? 18f : Tier(burned) == 1 ? 28f : 35f;
        public static float UvDeathSeconds(int partySize, MatchDifficulty difficulty) => 1f;
        public const int HuntersPerPlayer = 2;
    }

    public sealed class PurgeFishcatRefillSchedule
    {
        private bool _hasSpawned;
        private float _refillStartedAt;
        private int _lastPopulation;
        public bool IsDue(float now, int population, int cap, float cooldown)
        {
            if (population < _lastPopulation || population >= cap) _refillStartedAt = now;
            _lastPopulation = population;
            return population < cap && (!_hasSpawned || now - _refillStartedAt >= cooldown);
        }
        public void Spawned(float now)
        {
            _hasSpawned = true;
            _refillStartedAt = now;
            _lastPopulation++;
        }
        public void Reset() { _hasSpawned = false; _refillStartedAt = 0f; _lastPopulation = 0; }
    }

    public static class PurgeBossBalance
    {
        public static float SeekIntervalSeconds(int burned) => burned >= 7 ? 7f : burned >= 5 ? 10f : burned >= 3 ? 14f : 18f;
        public static float CalmSeconds(int burned) => burned >= 7 ? 10f : burned >= 5 ? 20f : burned >= 3 ? 30f : 40f;
        public static float PatrolSpeed(int burned) => burned >= 7 ? 6f : burned >= 5 ? 5.5f : burned >= 3 ? 5f : burned >= 1 ? 4.5f : 3.2f;
        public static float ChaseSpeed(int burned, MatchDifficulty difficulty)
        {
            float normalSpeed = burned >= 7 ? 8f : burned >= 5 ? 7.5f : burned >= 3 ? 7f : burned >= 1 ? 6.5f : 4f;
            return normalSpeed + (difficulty == MatchDifficulty.Easy ? -.5f : difficulty == MatchDifficulty.Hard ? .5f : 0f);
        }
        public static float HuntSeconds(int burned, float configuredBaseSeconds) =>
            configuredBaseSeconds + 30f + Mathf.Max(0, burned - 1) * 15f;
    }

    public enum PurgeBossMood { Calm, Warning, Hunting, Staggered }
    public struct PurgeAidSlot : INetworkStruct
    {
        public NetworkId Id;
        public TickTimer Refill;
        public int LastSpawnIndex;
        public Vector3 LastPosition;
    }
    public sealed partial class NetworkMatchState
    {
        private const float PurgeUvStaggerSeconds = 3.5f;
        private const float PurgeUvImmunitySeconds = 20f;
        [Networked] public PurgeBossMood PurgeMood { get; private set; }
        [Networked] public NetworkId PurgeBossId { get; private set; }
        [Networked] public TickTimer PurgeMoodTimer { get; private set; }
        [Networked] public TickTimer PurgeHuntTimer { get; private set; }
        [Networked] public TickTimer PurgeUvImmunity { get; private set; }
        [Networked] public float PurgeUvExposure { get; private set; }
        [Networked] public NetworkBool PurgeUvContact { get; private set; }
        [Networked] private PurgeBossMood PurgeMoodBeforeUvStagger { get; set; }
        [Networked] public int PurgeStaggers { get; private set; }
        [Networked] public int PurgeHuntsStarted { get; private set; }
        [Networked] public int PurgeHuntsEndedByUv { get; private set; }
        [Networked] public int PurgeHuntsEndedByTimeout { get; private set; }
        [Networked] public int PurgeUvStaggersTotal { get; private set; }
        [Networked] public float PurgeLastRitualElapsedSeconds { get; private set; }
        [Networked] public Vector3 PurgeRitualPosition { get; private set; }
        [Networked] public int PurgeRitualVersion { get; private set; }
        [Networked] public int PurgeAidAvailable { get; private set; }
        private const int PurgeAidCount = 9;
        [Networked, Capacity(PurgeAidCount)] public NetworkArray<PurgeAidSlot> PurgeAid => default;
        private StalkerFusionRuntime _purgeBoss;
        public int PurgeRageTier => HuntBurned >= 8 ? 3 : HuntBurned >= 6 ? 2 : HuntBurned >= 1 ? 1 : 0;
        [Networked] public int PurgePartySize { get; private set; }
        public int PurgeMinionCap => HuntBurned <= 0 ? 0 : (int)Authority.RemoteFixedBalanceSnapshot.GameplayValue("purgeMinionCap", PurgeFishcatBalance.Cap(HuntBurned,
            Mathf.Max(PurgePartySize, CountPurgeGameplayPlayers()),
            Authority.MatchAuthorityRuntime.Instance ? Authority.MatchAuthorityRuntime.Instance.Difficulty : MatchDifficulty.Normal));
        public float PurgeMinionSpawnCooldown => EchoProtocol.Networking.Authority.RemoteFixedBalanceSnapshot.GameplayValue(
            "purgeSpawnCooldown", PurgeFishcatBalance.SpawnCooldown(HuntBurned));
        public float PurgeFishcatUvDeathSeconds => PurgeFishcatBalance.UvDeathSeconds(
            Mathf.Max(PurgePartySize, CountPurgeGameplayPlayers()),
            Authority.MatchAuthorityRuntime.Instance ? Authority.MatchAuthorityRuntime.Instance.Difficulty : MatchDifficulty.Normal);
        public bool PurgeCoopAidEnabled => CountPurgeGameplayPlayers() >= 2
            && EchoProtocol.UI.LobbyGameplaySettings.Enabled("medkits", Runner);
        private int CountPurgeGameplayPlayers()
        {
            int count = 0;
            if (Runner != null)
                foreach (var player in Runner.ActivePlayers)
                    if (Runner.TryGetPlayerObject(player, out var obj) && obj != null && obj.IsValid
                        && obj.TryGetComponent<LobbyPlayerState>(out var lobby) && lobby.IsGameplayPlayer) count++;
            return Mathf.Clamp(count, 1, 4);
        }
        public int PurgeStaggersRequired => PurgeRageTier + 1;
        public float PurgeCalmSeconds => PurgeBossBalance.CalmSeconds(HuntBurned);
        public float PurgeHuntSeconds => PurgeBossBalance.HuntSeconds(HuntBurned,
            Authority.RemoteFixedBalanceSnapshot.GameplayValue("purgeHuntSeconds", 90f));
        public float PurgeChaseSpeed
        {
            get
            {
                var d = Authority.MatchAuthorityRuntime.Instance ? Authority.MatchAuthorityRuntime.Instance.Difficulty : MatchDifficulty.Normal;
                float speed = PurgeBossBalance.ChaseSpeed(HuntBurned, d);
                return (PurgeMood == PurgeBossMood.Hunting || PurgeMood == PurgeBossMood.Calm) && PurgeUvContact ? speed * .1f : speed;
            }
        }
        public void BindPurgeBoss(NetworkObject boss)
        {
            if (!Object.HasStateAuthority || !boss || PurgeBossId==boss.Id) return;
            PurgeBossId = boss.Id; _purgeBoss = boss.GetComponent<StalkerFusionRuntime>();
            PurgeMood = PurgeBossMood.Calm; PurgeMoodTimer = TickTimer.None;
            PurgeUvContact = false;
        }
        internal void RestorePurgeReferencesAfterHostMigration(NetworkObject boss,
            System.Collections.Generic.IReadOnlyDictionary<PlayerRef, PlayerRef> migratedActors)
        {
            if (PurgeBossId.IsValid && (boss == null || !boss.TryGetComponent(out _purgeBoss)))
                throw new System.InvalidOperationException("Purge snapshot is missing the authoritative Lizard.");
            if (boss != null) PurgeBossId = boss.Id;
            AlienHuntMission.Instance.ReconcileCarriersAfterHostMigration(migratedActors);
        }

        public void ProvokePurgeBoss()
        {
            if (!Object.HasStateAuthority || IsEnded || !AlienHuntMission.Instance || PurgeRageTier == 0 || PurgeMood != PurgeBossMood.Calm
                || !PurgeMoodTimer.ExpiredOrNotRunning(Runner)) return;
            BeginPurgeHunt();
        }
        private void BeginPurgeHunt()
        {
            if (!IsGameplayReleased || IsEnded) return;
            PurgeHuntsStarted++;
            PurgeMood = PurgeBossMood.Warning; PurgeMoodTimer = TickTimer.CreateFromSeconds(Runner,3);
            PurgeHuntTimer = TickTimer.CreateFromSeconds(Runner,PurgeHuntSeconds); PurgeStaggers=0; PurgeUvExposure=0;
            PurgeUvContact = false;
        }
        private static readonly Unity.Profiling.ProfilerMarker BurnCompletedMarker =
            new Unity.Profiling.ProfilerMarker("Purge.BurnCompleted");

        private void PurgeBurnCompleted(Vector3 position)
        {
            using var profile = BurnCompletedMarker.Auto();
            if (IsEnded) return;
            PurgeRitualPosition=position;PurgeRitualVersion++;
            PurgeLastRitualElapsedSeconds = Mathf.Clamp(EffectiveMatchDurationSeconds - Remaining(MatchTimer), 0f, EffectiveMatchDurationSeconds);
            Debug.Log($"[PURGE_BALANCE] Ritual {HuntBurned}/{AlienHuntMission.AlienCount} at {PurgeLastRitualElapsedSeconds:F1}s; hunts={PurgeHuntsStarted}, uvEnds={PurgeHuntsEndedByUv}, timeouts={PurgeHuntsEndedByTimeout}, uvStaggers={PurgeUvStaggersTotal}");
            if (PurgeRageTier == 0) return;
            if (PurgeMood == PurgeBossMood.Calm) BeginPurgeHunt();
            else PurgeHuntTimer = TickTimer.CreateFromSeconds(Runner,PurgeHuntSeconds);
        }
        public void PacifyPurgeBoss()
        {
            if (!Object.HasStateAuthority || IsEnded || !AlienHuntMission.Instance) return;
            PurgeMood = PurgeBossMood.Calm; PurgeMoodTimer=TickTimer.CreateFromSeconds(Runner,PurgeCalmSeconds);
            PurgeUvImmunity=TickTimer.CreateFromSeconds(Runner,PurgeUvImmunitySeconds);
            PurgeUvExposure=0; PurgeStaggers=0;
            PurgeUvContact = false;
        }
        private void CompletePurgeHunt(bool byUv)
        {
            if (byUv) PurgeHuntsEndedByUv++;
            else PurgeHuntsEndedByTimeout++;
            Debug.Log($"[PURGE_BALANCE] Hunt ended by {(byUv ? "UV" : "timeout")}; hunts={PurgeHuntsStarted}, uvEnds={PurgeHuntsEndedByUv}, timeouts={PurgeHuntsEndedByTimeout}, uvStaggers={PurgeUvStaggersTotal}");
            PacifyPurgeBoss();
        }
        private void TickPurgeDirector()
        {
            if (!Object.HasStateAuthority || !IsGameplayReleased || IsEnded) return;
            PurgePartySize = Mathf.Max(PurgePartySize, CountPurgeGameplayPlayers());
            if (!_purgeBoss && PurgeBossId.IsValid && Runner.TryFindObject(PurgeBossId, out var boss))
                _purgeBoss = boss.GetComponent<StalkerFusionRuntime>();
            if (_purgeBoss)
            {
                float delta = Runner.DeltaTime;
                // Once rituals awaken the boss, calm is a timed respite rather than a wait for another ritual.
                if (PurgeMood == PurgeBossMood.Calm && PurgeRageTier > 0 && PurgeMoodTimer.Expired(Runner))
                    BeginPurgeHunt();
                if (PurgeMood == PurgeBossMood.Warning && PurgeMoodTimer.Expired(Runner)) PurgeMood = PurgeBossMood.Hunting;
                else if (PurgeMood == PurgeBossMood.Staggered && PurgeMoodTimer.Expired(Runner))
                {
                    if (PurgeMoodBeforeUvStagger == PurgeBossMood.Calm) { PurgeMood = PurgeBossMood.Calm; PurgeMoodTimer = TickTimer.CreateFromSeconds(Runner, PurgeCalmSeconds); PurgeUvImmunity = TickTimer.CreateFromSeconds(Runner, PurgeUvImmunitySeconds); }
                    else if (PurgeStaggers >= PurgeStaggersRequired) CompletePurgeHunt(true);
                    else { PurgeMood = PurgeBossMood.Hunting; PurgeUvImmunity = TickTimer.CreateFromSeconds(Runner, PurgeUvImmunitySeconds); }
                }
                if (PurgeMood == PurgeBossMood.Hunting && PurgeHuntTimer.Expired(Runner)) CompletePurgeHunt(false);
                if (PurgeMood == PurgeBossMood.Calm || PurgeMood == PurgeBossMood.Hunting)
                {
                    int contributors = 0;
                    foreach (var player in Runner.ActivePlayers)
                        if (Runner.TryGetPlayerObject(player, out var obj) && obj && obj.TryGetComponent<NetworkPlayerFlashlight>(out var uv) && uv.ResonanceActive && uv.PurgeBossTarget == _purgeBoss) contributors++;
                    PurgeUvContact = contributors > 0 && PurgeUvImmunity.ExpiredOrNotRunning(Runner);
                    PurgeUvExposure = PurgeUvContact ? PurgeUvExposure + delta * ResonanceRules.ContributionSpeed(contributors) : PurgeUvImmunity.ExpiredOrNotRunning(Runner) ? Mathf.Max(0f, PurgeUvExposure - delta) : 0f;
                    if (PurgeUvExposure >= 2.25f) { PurgeMoodBeforeUvStagger = PurgeMood; PurgeStaggers++; PurgeUvStaggersTotal++; PurgeUvExposure = 0f; PurgeUvContact = false; PurgeMood = PurgeBossMood.Staggered; PurgeMoodTimer = TickTimer.CreateFromSeconds(Runner, PurgeUvStaggerSeconds); }
                }
                else { PurgeUvExposure = 0f; PurgeUvContact = false; }
                var controller = _purgeBoss.GetComponent<EchoProtocol.AI.Stalker.StalkerController>();
                if (controller) controller.ApplyPurgePolicy(PurgeRageTier == 0 || PurgeMood == PurgeBossMood.Hunting, PurgeMood == PurgeBossMood.Warning || PurgeMood == PurgeBossMood.Staggered || IsEnded, PurgeChaseSpeed, PurgeBossBalance.PatrolSpeed(HuntBurned));
            }
            else PurgeUvContact = false;
            TickPurgeAid();
        }
        private void TickPurgeAid()
        {
            var mission=AlienHuntMission.Instance; if(!mission || !_teamToolPickupCatalog) return;
            if (!PurgeCoopAidEnabled)
            {
                // Remove only unclaimed supplies; never take a carried kit away.
                for (int i = 0; i < PurgeAidCount; i++)
                {
                    var slot = PurgeAid[i];
                    if (slot.Id.IsValid && Runner.TryFindObject(slot.Id, out var pickup) && pickup != null)
                    {
                        bool unclaimed = pickup.TryGetComponent<NetworkTeamToolPickup>(out var team) && team.IsAvailable
                            || pickup.TryGetComponent<NetworkToolPickup>(out var tool) && !tool.IsPickedUp;
                        if (unclaimed) Runner.Despawn(pickup);
                    }
                    PurgeAid.Set(i, default);
                }
                PurgeAidAvailable = 0;
                return;
            }
            var prefab = _teamToolPickupCatalog.GetPrefab(
                LobbyPlayerState.FirstAidKitToolId);

            if (!prefab) return;

            int available = 0;

            for (int i = 0; i < PurgeAidCount; i++)
            {
                var slot=PurgeAid[i];
                NetworkObject oldPickup = null;
                if (slot.Id.IsValid)
                    Runner.TryFindObject(slot.Id, out oldPickup);

                bool onFloor = oldPickup &&
                    ((oldPickup.TryGetComponent<NetworkTeamToolPickup>(out var teamTool) && teamTool.IsAvailable)
                    || (oldPickup.TryGetComponent<NetworkToolPickup>(out var pickup) && !pickup.IsPickedUp));

                if (onFloor)
                {
                    available++;
                    continue;
                }

                if (slot.Id.IsValid && !slot.Refill.IsRunning)
                    slot.Refill = TickTimer.CreateFromSeconds(Runner, 45f);

                if (slot.Refill.IsRunning && !slot.Refill.Expired(Runner))
                {
                    PurgeAid.Set(i, slot);
                    continue;
                }

                if (TryFindPurgeAidPosition(i, slot, out var position, out int spawnIndex))
                {
                    var spawned = Runner.Spawn(prefab, position, Quaternion.identity);
                    if (spawned)
                    {
                        if (oldPickup) Runner.Despawn(oldPickup);
                        slot.Id = spawned.Id;
                        slot.LastSpawnIndex = spawnIndex;
                        slot.LastPosition = position;
                        slot.Refill = TickTimer.None;
                        available++;
                    }
                }
                else slot.Refill = TickTimer.CreateFromSeconds(Runner, 3f);

                PurgeAid.Set(i, slot);
            }
            PurgeAidAvailable = available;
        }

        private bool TryFindPurgeAidPosition(int slotIndex, PurgeAidSlot slot, out Vector3 position, out int spawnIndex)
        {
            position = default;
            spawnIndex = -1;
            var mission = AlienHuntMission.Instance;
            if (!mission) return false;
            var path = new NavMeshPath();

            for (int attempt = 0; attempt < 180; attempt++)
            {
                int candidateIndex = Random.Range(0, 18);
                if (slot.Id.IsValid && candidateIndex == slot.LastSpawnIndex) continue;
                Vector3 origin = mission.Actors[9 + candidateIndex].Home;
                Vector2 offset = Random.insideUnitCircle * 5f;
                if (offset.sqrMagnitude < 4f) continue;
                Vector3 candidate = origin + new Vector3(offset.x, 0f, offset.y);
                if (!NavMesh.SamplePosition(candidate, out var hit, 1.5f, NavMesh.AllAreas)) continue;
                if (Mathf.Abs(hit.position.y - origin.y) > 1.5f) continue;
                if (slot.Id.IsValid && Vector3.Distance(hit.position, slot.LastPosition) < 6f) continue;
                if (!NavMesh.CalculatePath(origin, hit.position, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete) continue;
                if (Physics.CheckCapsule(hit.position + Vector3.up * .35f, hit.position + Vector3.up * 1.1f, .35f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) continue;
                bool occupied = false;
                for (int j = 0; j < PurgeAidCount; j++)
                {
                    if (j == slotIndex) continue;
                    var other = PurgeAid[j];
                    if (!other.Id.IsValid || !Runner.TryFindObject(other.Id, out var obj)) continue;
                    bool active = obj.TryGetComponent<NetworkTeamToolPickup>(out var tool) && tool.IsAvailable;
                    if (!active && obj.TryGetComponent<NetworkToolPickup>(out var otherPickup)) active = !otherPickup.IsPickedUp;
                    if (active && Vector3.Distance(hit.position, obj.transform.position) < 12f) { occupied = true; break; }
                }
                if (occupied) continue;
                position = hit.position;
                spawnIndex = candidateIndex;
                return true;
            }
            return false;
        }
    }
}
