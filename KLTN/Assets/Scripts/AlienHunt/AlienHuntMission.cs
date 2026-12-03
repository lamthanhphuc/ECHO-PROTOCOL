using EchoProtocol.Networking.Authority;
using EchoProtocol.Settings;
using Fusion;
using UnityEngine;
using UnityEngine.AI;

namespace EchoProtocol.Networking
{
    [DefaultExecutionOrder(-150)]
    public sealed class AlienHuntMission : MonoBehaviour
    {
        public const string SceneName = "Scene_B";
        public const int AlienCount = 9;
        public const int FurnaceCapacity = 3;
        public const int JerrycanCount = 10;
        public const int MeatCount = 17;
        public const int EntityCount = 27 + MeatCount;
        [SerializeField] private bool showPurgeDiagnostics;
        [SerializeField] private float meatRespawnSeconds = 60f;
        [SerializeField] private float lowSupplyRespawnSeconds = 15f;
        [SerializeField] private AlienHuntActor[] actors;
        [SerializeField] private AlienHuntFurnace[] furnaces;
        [SerializeField] private float roamRadius = 8f;
        [SerializeField] private float baitRadius = 24f;
        [SerializeField] private float eatingSeconds = 4.84f;
        [SerializeField] private float stunnedSeconds = 30f;
        [SerializeField] private float burnSeconds = 8f;
        [SerializeField] private float droppedJerrycanRecoverySeconds = 90f;
        [SerializeField, Min(1f)]
        private float jerrycanRespawnSeconds = 90f;
        private readonly HuntEntityState[] _offline = new HuntEntityState[EntityCount];
        private readonly HuntFurnaceState[] _offlineFurnaces = new HuntFurnaceState[3];
        private bool _offlineReady;
        private int _offlineBurned;
        private GameObject _offlinePlayer;
        private float _dropHintUntil;
        private float _offlineLastAlienSearchSeconds;

        internal int FindNearestUncaughtAlien(Vector3 origin)
        {
            if (!Ready || Completed) return -1;
            int nearest = -1;
            float bestDistance = float.PositiveInfinity;
            for (int i = 0; i < AlienCount; i++)
            {
                var state = Read(i);
                if (state.Stage >= (int)AlienStage.Carried) continue;
                float distance = (state.Position - origin).sqrMagnitude;
                if (distance >= bestDistance) continue;
                nearest = i;
                bestDistance = distance;
            }
            return nearest;
        }

        private int SearchHintLevel()
        {
            float elapsed = _offlineLastAlienSearchSeconds;
            if (NetworkReady)
                elapsed = Match.LastAlienHintStart.IsRunning
                    ? 180f - (Match.LastAlienHintStart.RemainingTime(Match.Runner) ?? 0f) : 0f;
            return elapsed >= 180f ? 3 : elapsed >= 120f ? 2 : elapsed >= 60f ? 1 : 0;
        }

        internal int LastAlienHintLevel(int alienIndex)
        {
            if (!Ready || Completed || Burned != AlienCount - 1
                || Read(alienIndex).Stage >= (int)AlienStage.Carried) return 0;
            return SearchHintLevel();
        }

        private string DescribeAlienHint()
        {
            if (!Ready || Completed) return string.Empty;
            int level = SearchHintLevel();
            if (level < 2) return string.Empty;
            var camera = Camera.main;
            int index = FindNearestUncaughtAlien(camera ? camera.transform.position : transform.position);
            if (index < 0) return string.Empty;
            Vector3 position = Read(index).Position;
            int landmark = 0;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < furnaces.Length; i++)
            {
                if (!furnaces[i]) continue;
                float distance = (furnaces[i].transform.position - position).sqrMagnitude;
                if (distance >= nearest) continue;
                nearest = distance;
                landmark = i + 1;
            }
            string hint = landmark == 0
                ? GameLanguage.Choose("Có dấu vết Alien ở Vùng Ngập", "Alien traces detected in the Flooded Grounds")
                : GameLanguage.Choose($"Có dấu vết Alien ở khu vực lò {landmark}",
                    $"Alien traces detected near furnace {landmark}");
            if (level < 3 || !camera) return hint;

            // Point to a 40 m search cell, not to the creature.
            const float cellSize = 40f;
            Vector3 center = new Vector3((Mathf.Floor(position.x / cellSize) + .5f) * cellSize,
                0f, (Mathf.Floor(position.z / cellSize) + .5f) * cellSize);
            Vector3 offset = center - camera.transform.position;
            offset.y = 0f;
            if (Mathf.Abs(offset.x) <= cellSize / 2f && Mathf.Abs(offset.z) <= cellSize / 2f)
                return hint + GameLanguage.Choose(" · Trong vùng tìm kiếm", " · Inside the search area");
            float angle = Vector3.SignedAngle(Vector3.ProjectOnPlane(camera.transform.forward, Vector3.up), offset, Vector3.up);
            string direction = Mathf.Abs(angle) <= 45f ? "↑" : Mathf.Abs(angle) >= 135f ? "↓" : angle > 0 ? "→" : "←";
            return hint + GameLanguage.Choose(" · Vùng tìm kiếm ", " · Search area ") + direction;
        }
        private NetworkMatchState Match => NetworkMatchState.Instance;
        private bool NetworkReady => Match && Match.Object && Match.Object.IsValid;
        public bool Ready => NetworkReady ? Match.HuntReady : _offlineReady;
        public bool Completed => NetworkReady ? Match.IsEnded : _offlineBurned >= AlienCount;
        public bool Authority => NetworkReady ? Match.Object.HasStateAuthority : _offlineReady;
        public int Burned => NetworkReady ? Match.HuntBurned : _offlineBurned;
        public AlienHuntActor[] Actors => actors;
        public AlienHuntFurnace[] Furnaces => furnaces;
        public static AlienHuntMission Instance { get; private set; }
        private PlayerRef LocalPlayer => NetworkReady ? Match.Runner.LocalPlayer : PlayerRef.FromIndex(0);
        public int LocalHeldIndex => Ready ? HeldIndex(LocalPlayer) : -1;
        public bool LocalPlacementRejected => Time.unscaledTime < _dropHintUntil;

        public static bool IsCarrying(GameObject player) => GetHeldKind(player).HasValue;

        public static HuntKind? GetHeldKind(GameObject player)
        {
            var m = Instance; if (!m || !m.Ready || !player) return null;
            var obj = player.GetComponentInParent<NetworkObject>();
            int held = m.HeldIndex(obj && obj.IsValid ? obj.InputAuthority : m.LocalPlayer);
            return held >= 0 ? m.Actors[held].Kind : (HuntKind?)null;
        }
        public static string InteractKey => EchoProtocol.Settings.GameplayInputSettings.GetKeyLabel(EchoProtocol.Settings.GameplayAction.Interact);
        private float DifficultyScale => EchoProtocol.Networking.Authority.MatchAuthorityRuntime.Instance
            ? (EchoProtocol.Networking.Authority.MatchAuthorityRuntime.Instance.Difficulty == EchoProtocol.Gameplay.MatchDifficulty.Easy ? .8f
                : EchoProtocol.Networking.Authority.MatchAuthorityRuntime.Instance.Difficulty == EchoProtocol.Gameplay.MatchDifficulty.Hard ? 1.25f : 1f) : 1f;
        private float StunDuration => stunnedSeconds / DifficultyScale;
        public void Configure(AlienHuntActor[] entities, AlienHuntFurnace[] stations)
        { actors = entities; furnaces = stations; }

        private void Awake() { Instance = this; }
        private void OnDestroy() { if (Instance == this) Instance = null; }
        private void Start()
        {
            // A direct Editor scene preview uses the same simulation without a Photon session.
            if (!FindAnyObjectByType<NetworkBootstrap>())
            { _offlineReady = true; Initialize(); }
        }
        private void FixedUpdate()
        { if (_offlineReady && !NetworkReady && !Completed) Tick(Time.fixedDeltaTime); }
        private void LateUpdate()
        {
            ApplyNetworkNestHomes();
        }

        public void ApplyNetworkNestHomes()
        {
            if (!NetworkReady || !Match.HuntReady)
                return;

            for (int i = 0; i < AlienCount; i++)
                actors[i].RelocateNestHome(Match.HuntNestPositions[i]);
        }

        private void RandomizeNests()
        {
            var triangulation = NavMesh.CalculateTriangulation();
            int triangleCount = triangulation.indices.Length / 3;
            var selected = new Vector3[AlienCount];
            if (triangleCount == 0)
            {
                for (int i = 0; i < AlienCount; i++)
                    if (NetworkReady)
                        Match.HuntNestPositions.Set(i, actors[i].Home);

                Debug.LogError("[AlienHunt] NavMesh triangulation is empty.");
                return;
            }
            var path = new NavMeshPath();

            for (int i = 0; i < AlienCount; i++)
            {
                bool found = false;
                Vector3 originalHome = actors[i].Home;
                Vector3 originalNest = actors[i].transform.parent.position;
                Vector3 localOffset = originalHome - originalNest;

                for (int attempt = 0; attempt < 512; attempt++)
                {
                    int triangle = Random.Range(0, triangleCount) * 3;
                    Vector3 nestPosition = (triangulation.vertices[triangulation.indices[triangle]]
                        + triangulation.vertices[triangulation.indices[triangle + 1]]
                        + triangulation.vertices[triangulation.indices[triangle + 2]]) / 3f;
                    if (nestPosition.x < 430f || nestPosition.x > 660f || nestPosition.z < 300f || nestPosition.z > 650f || nestPosition.y < 16.15f) continue;
                    if (!NavMesh.SamplePosition(nestPosition + localOffset, out var hit, 1.5f, NavMesh.AllAreas)) continue;
                    Vector3 home = hit.position;
                    Vector3 actualNest = originalNest + home - originalHome;
                    if (Vector3.Distance(actualNest, nestPosition) > 1.5f || Vector3.Distance(home, originalHome) < 10f) continue;
                    if (!AlienHuntActor.TryNestGround(actors[i].transform.parent, home - originalHome, out _)) continue;

                    bool separated = true;
                    for (int j = 0; j < i; j++)
                        if (Vector3.Distance(home, selected[j]) < 18f) { separated = false; break; }
                    if (!separated) continue;
                    // Keep unprocessed authored nests available as safe fallbacks.
                    for (int j = i + 1; j < AlienCount; j++)
                    {
                        if (Vector3.Distance(home, actors[j].Home) < 18f)
                        {
                            separated = false;
                            break;
                        }
                    }

                    if (!separated) continue;
                    foreach (var furnace in furnaces)
                        if (Vector3.Distance(actualNest, furnace.transform.position) < 12f) { separated = false; break; }
                    if (!separated) continue;
                    bool blocked = System.Array.Exists(
                        Physics.OverlapCapsule(
                            home + Vector3.up * .65f,
                            home + Vector3.up * 1.3f,
                            .45f,
                            Physics.DefaultRaycastLayers,
                            QueryTriggerInteraction.Ignore),
                        collider => collider &&
                            !(collider is TerrainCollider) &&
                            !collider.transform.IsChildOf(actors[i].transform.parent));

                    if (blocked) continue;
                    if (!NavMesh.CalculatePath(actors[0].Home, home, NavMesh.AllAreas, path) || path.status != NavMeshPathStatus.PathComplete) continue;

                    selected[i] = home;
                    found = true;
                    break;
                }
                if (!found)
                {
                    selected[i] = originalHome;
                    Debug.LogWarning(
                        $"[AlienHunt] Nest {i} kept its original position.");
                }
            }

            for (int i = 0; i < AlienCount; i++)
            {
                if (NetworkReady) Match.HuntNestPositions.Set(i, selected[i]);
                actors[i].RelocateNestHome(selected[i]);
            }
            Physics.SyncTransforms();
        }
        // Input is routed through the existing player drop handler, before normal tools.
        public bool TryDropLocal(GameObject interactor)
        {
            if (!Ready || Completed || LocalHeldIndex < 0) return false;
            if (!PlayerInteractionControlLock.IsGameplayInputBlocked(interactor))
            {
                if (!interactor || !TryDropPose(LocalHeldIndex, interactor.transform, out _, out _))
                    _dropHintUntil = Time.unscaledTime + 3f;
                else Request(-2, -1, interactor);
            }
            return true; // Consume input even if placement fails; never drop a second item.
        }
        public HuntEntityState Read(int i) => NetworkReady ? Match.HuntEntities[i] : _offline[i];

        internal void ReconcileCarriersAfterHostMigration(
            System.Collections.Generic.IReadOnlyDictionary<PlayerRef, PlayerRef> migratedActors)
        {
            if (!NetworkReady || !Match.HuntReady) return;
            for (int i = 0; i < actors.Length; i++)
            {
                var state = Read(i);
                if (!state.Carrier.IsRealPlayer) continue;
                if (migratedActors.TryGetValue(state.Carrier, out var carrier))
                    state.Carrier = carrier;
                else
                    RecoverUnattendedItem(i, ref state, state.Position);
                Write(i, state);
            }
        }
        private void Write(int i, HuntEntityState value)
        { if (NetworkReady) Match.HuntEntities.Set(i, value); else _offline[i] = value; }
        public HuntFurnaceState ReadFurnace(int i) => NetworkReady ? Match.HuntFurnaces[i] : _offlineFurnaces[i];
        private void WriteFurnace(int i, HuntFurnaceState value)
        { if (NetworkReady) Match.HuntFurnaces.Set(i, value); else _offlineFurnaces[i] = value; }
        public void Initialize()
        {
            RandomizeNests();
            for (int i = 0; i < actors.Length; i++) Write(i, new HuntEntityState
            { Position = actors[i].Home, LastGroundPosition = actors[i].Home, Rotation = actors[i].HomeRotation, Target = -1, NestIndex = i < AlienCount ? i : -1 });
            // Keep all 18 authored candidates, but enable only 10 unique locations per match.
            // Initialize runs on state authority; the selected stages are replicated to every client.
            var fuelSlots = new System.Collections.Generic.List<int>();
            for (int i = 0; i < actors.Length; i++)
                if (actors[i].Kind == HuntKind.Jerrycan) fuelSlots.Add(i);
            for (int i = 0; i < fuelSlots.Count; i++)
            {
                int chosen = Random.Range(i, fuelSlots.Count);
                int slot = fuelSlots[chosen]; fuelSlots[chosen] = fuelSlots[i]; fuelSlots[i] = slot;
                if (i < JerrycanCount) continue;
                var unused = Read(slot);
                unused.Stage = 3;
                unused.Remaining = -1f;
                Write(slot, unused);
            }
            for (int i = 0; i < furnaces.Length; i++) WriteFurnace(i, default);
        }
        public int HeldIndex(PlayerRef player)
        {
            if (player.IsNone) return -1;
            for (int i = 0; i < actors.Length; i++) if (Read(i).Carrier == player) return i;
            return -1;
        }
        public bool DebugCompleteNextFurnace(int count, PlayerRef player)
        {
            if (!Authority || !Ready || Completed ||
                (count != 1 && count != FurnaceCapacity))
                return false;

            for (int i = 0; i < furnaces.Length; i++)
            {
                var furnace = ReadFurnace(i);
                if (furnace.BurnedCount >= FurnaceCapacity) continue;

                int amount = Mathf.Min(
                    count, FurnaceCapacity - furnace.BurnedCount);

                int[] victims = new int[amount];
                int found = 0;
                int onPan = furnace.AlienSlot - 1;

                if (onPan >= 0 && onPan < AlienCount &&
                    Read(onPan).Stage != (int)AlienStage.Burned)
                {
                    victims[found++] = onPan;
                }

                for (int alien = 0; alien < AlienCount && found < amount; alien++)
                {
                    var state = Read(alien);

                    if (alien == onPan ||
                        state.Stage == (int)AlienStage.Burned ||
                        state.Stage == (int)AlienStage.OnPan ||
                        state.Stage == (int)AlienStage.Burning)
                        continue;

                    victims[found++] = alien;
                }

                if (found != amount) return false;

                foreach (int alien in victims)
                {
                    var state = Read(alien);
                    state.Stage = (int)AlienStage.Burned;
                    state.Carrier = PlayerRef.None;
                    state.Target = -1;
                    Write(alien, state);
                }

                furnace.BurnedCount += amount;
                furnace.AlienSlot = 0;
                furnace.Fuel = 0;
                furnace.BurnRemaining = 0f;
                WriteFurnace(i, furnace);

                if (NetworkReady)
                {
                    MatchAuthorityRuntime.Instance?.RecordObjectiveContribution(player);
                    for (int n = 0; n < amount; n++)
                        Match.RecordHuntBurn(furnaces[i].transform.position);
                }
                else
                {
                    _offlineBurned += amount;
                }

                Debug.Log(
                    $"[AlienHuntCheat] Furnace {i + 1}: " +
                    $"{furnace.BurnedCount}/{FurnaceCapacity}");
                return true;
            }

            return false;
        }
        public bool DebugGive(PlayerRef player, HuntKind kind)
        {
            if (!Authority || !Ready || Completed || HeldIndex(player) >= 0 || kind == HuntKind.Alien) return false;
            for (int i = 0; i < actors.Length; i++)
            {
                if (actors[i].Kind != kind) continue;
                var state = Read(i);
                if (!state.Carrier.IsNone || (state.Stage != 0 && !(kind == HuntKind.Meat && state.Stage == 2 && !IsBaitClaimed(i)))) continue;
                state.Stage = 1;
                state.Carrier = player;
                state.LastGroundPosition = state.Position;
                Write(i, state);
                return true;
            }
            return false;
        }
        public bool IsBaitClaimed(int index)
        {
            for (int i = 0; i < AlienCount; i++)
            {
                var s = Read(i);
                if ((s.Stage == (int)AlienStage.Running || s.Stage == (int)AlienStage.Eating) && s.Target == index) return true;
            }
            return false;
        }
        public void Request(int entity, int furnace, GameObject interactor)
        {
            if (NetworkReady) { Match.RequestHuntAction(entity, furnace); return; }
            if (!_offlineReady) return;
            if (interactor) _offlinePlayer = interactor;
            if (_offlinePlayer) Act(LocalPlayer, _offlinePlayer.transform, entity, furnace);
        }
        private Transform Carrier(PlayerRef player)
        {
            if (NetworkReady) return Match.Runner.TryGetPlayerObject(player, out var obj) && obj ? obj.transform : null;
            return _offlinePlayer ? _offlinePlayer.transform : null;
        }
        public bool HasHumanoidCarrier(PlayerRef player)
        {
            var owner = Carrier(player);
            return owner && owner.GetComponentInChildren<PlayerCharacterPresenter>()?.UsesHumanoidGrip == true;
        }
        public bool HasMercenaryCarrier(PlayerRef player)
        {
            var owner = Carrier(player);
            return owner && owner.GetComponentInChildren<PlayerCharacterPresenter>()?.IsMercenary == true;
        }
        public void HeldPose(PlayerRef carrier, HuntKind kind, out Vector3 position, out Quaternion rotation, bool presentation)
        {
            var owner = Carrier(carrier);
            if (!owner) { position = transform.position; rotation = Quaternion.identity; return; }
            ResolveHeldPose(owner, kind, out position, out rotation, presentation);
        }
        public static void ResolveHeldPose(Transform owner, HuntKind kind, out Vector3 position, out Quaternion rotation, bool presentation)
        {
            var anchor = PlayerHeldItemAnchor.ResolveRightHandAnchor(owner.gameObject);
            // The meshes have different pivots. Keep their grip points at the right
            // hand and rotate from the player's heading so the alien and can stay upright.
            var heading = Quaternion.Euler(0f, owner.eulerAngles.y, 0f);
            Vector3 grip;
            if (kind == HuntKind.Alien)
            {
                rotation = heading;
                grip = new Vector3(.05f, .61f, .15f); // middle of the torso
            }
            else if (kind == HuntKind.Jerrycan)
            {
                rotation = heading;
                grip = new Vector3(0f, .39f * AlienHuntActor.JerrycanVisualScale, 0f); // top handle
            }
            else
            {
                rotation = heading * Quaternion.Euler(15f, 0f, 0f) * Quaternion.Euler(0f, 0f, 75f);
                grip = new Vector3(-.04f, .54f, 0f); // middle of the narrow bone
            }
            var hand = anchor.position + owner.forward * .08f;
            var character = owner.GetComponentInChildren<PlayerCharacterPresenter>();
            if (presentation && character != null && character.UsesHumanoidGrip)
                hand = character.RightPalmContact(anchor.position);
            if (presentation && kind != HuntKind.Alien && character != null && character.UsesHumanoidGrip)
                hand += Vector3.up * .05f - owner.forward * .08f;
            position = hand - rotation * grip;
        }
        public bool Act(PlayerRef player, Transform owner, int entity, int furnace)
        {
            if (!Ready || Completed || !owner) return false;
            int held = HeldIndex(player);
            if (entity == -2) return held >= 0 && Drop(held, owner);
            if (furnace >= 0)
            {
                if (furnace >= furnaces.Length || !Near(owner.position, furnaces[furnace])) return false;
                var f = ReadFurnace(furnace);
                if (f.BurnRemaining > 0 || f.BurnedCount >= FurnaceCapacity) return false;
                // Ignition is a furnace action. A carried item must not block it.
                if (f.Fuel > 0 && f.AlienSlot > 0)
                {
                    f.BurnRemaining = burnSeconds * DifficultyScale;
                    var burningAlien = Read(f.AlienSlot - 1);
                    burningAlien.Stage = (int)AlienStage.Burning;
                    Write(f.AlienSlot - 1, burningAlien);
                    WriteFurnace(furnace, f);
                    return true;
                }
                if (held >= 0)
                {
                    var h = Read(held);
                    if (actors[held].Kind == HuntKind.Jerrycan && f.Fuel == 0)
                    {
                        f.Fuel = 1;
                        h.Stage = 3;
                        h.Remaining = jerrycanRespawnSeconds;
                    }
                    else if (actors[held].Kind == HuntKind.Alien && f.AlienSlot == 0 && f.Fuel > 0)
                    { f.AlienSlot = held + 1; h.Stage = (int)AlienStage.OnPan; h.Position = furnaces[furnace].Pan.position;
                        h.Rotation = furnaces[furnace].Pan.rotation; }
                    else return false;
                    h.Carrier = PlayerRef.None; Write(held, h); WriteFurnace(furnace, f); return true;
                }
                return false;
            }
            if (entity < 0 || entity >= actors.Length || held >= 0 || !Near(owner.position, actors[entity])) return false;
            var state = Read(entity); var kind = actors[entity].Kind;
            bool pickable = kind == HuntKind.Alien ? (state.Stage == (int)AlienStage.Stunned || state.Stage == (int)AlienStage.Eating)
                : state.Stage == 0 || (kind == HuntKind.Meat && state.Stage == 2 && !IsBaitClaimed(entity));
            if (!pickable || !state.Carrier.IsNone) return false;
            if (kind == HuntKind.Alien && state.Stage == (int)AlienStage.Eating)
            {
                // Catching during the meal consumes this bait once and starts its normal refill timer.
                if (state.Target >= 0 && state.Target < actors.Length && actors[state.Target].Kind == HuntKind.Meat)
                {
                    var bait = Read(state.Target);
                    bait.Stage = 3; bait.Remaining = meatRespawnSeconds;
                    Write(state.Target, bait);
                }
                if (actors[entity].Agent) actors[entity].Agent.enabled = false;
            }
            if (!NetworkReady && kind == HuntKind.Alien) _offlineLastAlienSearchSeconds = 0f;
            state.Stage = kind == HuntKind.Alien ? (int)AlienStage.Carried : 1;
            state.LastGroundPosition = state.Position; state.Carrier = player; state.Target = -1; Write(entity, state); return true;
        }
        private static bool Near(Vector3 position, Component target)
        {
            float distance = (target.transform.position - position).sqrMagnitude;
            foreach (var c in target.GetComponentsInChildren<Collider>()) if (c.enabled)
            {
                var closest = c is MeshCollider mesh && !mesh.convex ? c.bounds.ClosestPoint(position) : c.ClosestPoint(position);
                distance = Mathf.Min(distance, (closest - position).sqrMagnitude);
            }
            return distance <= 16f;
        }
        private bool TryDropPose(int index, Transform owner, out Vector3 floor, out Quaternion floorRotation)
        {
            ItemDropPlacementUtility.GetFloorSnappedPose(owner, owner, 1.2f, 0f, out floor, out floorRotation);
            var actor = actors[index];
            if (actor.Kind == HuntKind.Meat || actor.Kind == HuntKind.Jerrycan)
            {
                // These pickup colliders are triggers, so placement must account for the
                // model pivot rather than relying on a physics collision to settle it.
                var box = actor.GetComponent<BoxCollider>();
                if (box)
                    floor.y -= (box.center.y - box.size.y * .5f) * actor.transform.lossyScale.y;
            }
            if (actor.Kind == HuntKind.Alien)
            {
                // Keep a dropped alien on the connected roaming network so it can wake and return.
                bool found = false; var path = new NavMeshPath();
                for (int step = 0; step < 5; step++)
                {
                    var candidate = Vector3.Lerp(floor, owner.position, step / 4f);
                    if (!NavMesh.SamplePosition(candidate,out var nav, .75f, NavMesh.AllAreas)) continue;
                    if (!NavMesh.CalculatePath(nav.position,actors[0].Home,NavMesh.AllAreas,path)
                        || path.status != NavMeshPathStatus.PathComplete) continue;
                    floor = nav.position; found = true; break;
                }
                if (!found) return false; // Keep the alien in hand; never strand it on a disconnected floor.
            }
            return true;
        }
        private bool Drop(int index, Transform owner)
        {
            if (!TryDropPose(index, owner, out var floor, out var floorRotation)) return false;
            var s = Read(index);
            s.Position = floor; s.Rotation = floorRotation; s.Carrier = PlayerRef.None;
            s.Stage = actors[index].Kind == HuntKind.Alien ? (int)AlienStage.Stunned : actors[index].Kind == HuntKind.Meat ? 2 : 0;
            s.LastGroundPosition = s.Position; s.Fleeing = false;
            s.Remaining = actors[index].Kind == HuntKind.Meat ? 120f :
                actors[index].Kind == HuntKind.Jerrycan ? droppedJerrycanRecoverySeconds : StunDuration;
            Write(index, s); return true;
        }
        public void Tick(float delta)
        {
            if (!NetworkReady)
                _offlineLastAlienSearchSeconds = FindNearestUncaughtAlien(Vector3.zero) >= 0
                    ? _offlineLastAlienSearchSeconds + delta : 0f;
            int availableMeat = 0;
            for (int i = 27; i < actors.Length; i++)
            {
                var bait = Read(i);
                if (bait.Carrier.IsNone && (bait.Stage == 0 || bait.Stage == 2) && !IsBaitClaimed(i)) availableMeat++;
            }
            int activeJerrycans = 0;

            for (int i = 9; i < 27; i++)
            {
                var fuel = Read(i);
                if (fuel.Stage == 0 || fuel.Stage == 1)
                    activeJerrycans++;
            }
            for (int i = 0; i < actors.Length; i++)
            {
                var actor = actors[i]; var s = Read(i);
                if (!s.Carrier.IsNone)
                {
                    var owner = Carrier(s.Carrier);
                    bool invalid = !owner || (owner.TryGetComponent<NetworkPlayerLifeState>(out var life) && !life.CanInitiateAction);
                    if (invalid)
                    {
                        RecoverUnattendedItem(i, ref s, owner ? owner.position : s.Position);
                    }
                    else
                    {
                        var safe = SafeRecoveryFloor(owner.position, s.LastGroundPosition);
                        if (actor.Kind != HuntKind.Alien || CanReturnToNests(safe)) s.LastGroundPosition = safe;
                        HeldPose(s.Carrier, actor.Kind, out s.Position, out s.Rotation, false);
                    }
                    if (actor.Agent) actor.Agent.enabled = false;
                    Write(i, s); continue;
                }
                if (actor.Kind != HuntKind.Alien)
                {
                    if (actor.Kind == HuntKind.Jerrycan && s.Stage == 0 && s.Remaining > 0f)
                    {
                        s.Remaining -= delta;
                        if (s.Remaining <= 0f)
                        { s.Position = actor.Home; s.Rotation = actor.HomeRotation; s.Remaining = 0f; }
                        Write(i, s);
                    }
                    if (actor.Kind == HuntKind.Jerrycan &&
                        s.Stage == 3 && s.Remaining >= 0f)
                    {
                        s.Remaining = Mathf.Max(0f, s.Remaining - delta);

                        if (s.Remaining <= 0f &&
                            activeJerrycans < JerrycanCount)
                        {
                            s.Stage = 0;
                            s.Position = actor.Home;
                            s.Rotation = actor.HomeRotation;
                            s.LastGroundPosition = s.Position;
                            activeJerrycans++;
                        }

                        Write(i, s);
                    }
                    if (actor.Kind == HuntKind.Meat && s.Stage == 3)
                    {
                        s.Remaining -= delta;
                        if (s.Remaining <= 0 || (availableMeat < 3 && s.Remaining <= meatRespawnSeconds - lowSupplyRespawnSeconds))
                        { s.Stage = 0; s.Position = actor.Home; s.Rotation = actor.HomeRotation; availableMeat++; }
                        Write(i, s);
                    }
                    if (actor.Kind == HuntKind.Meat && s.Stage == 2 && !IsBaitClaimed(i))
                    {
                        s.Remaining -= delta;
                        if (s.Remaining <= 0)
                        { s.Stage = 0; s.Position = actor.Home; s.Rotation = actor.HomeRotation; }
                        Write(i, s);
                    }
                    continue;
                }
                s.BaitCooldown = Mathf.Max(0, s.BaitCooldown - delta);
                var stage = (AlienStage)s.Stage;
                var agent = actor.Agent;
                if (stage >= AlienStage.Stunned)
                {
                    if (agent) agent.enabled = false;
                    if (stage == AlienStage.Stunned)
                    {
                        s.Remaining -= delta;
                        if (s.Remaining <= 0)
                        { s.NestIndex = ChooseVacantNest(i, s); s.Stage = 0; s.Target = -1; s.Returning = true;
                            s.ProgressPosition = s.Position; s.StuckSeconds = 0f; s.TravelSeconds = 0f; }
                    }
                    Write(i, s); continue;
                }
                if (!agent.enabled)
                {
                    actor.transform.SetPositionAndRotation(s.Position, s.Rotation); agent.enabled = true;
                    if (!agent.isOnNavMesh || !agent.Warp(s.Position))
                    {
                        agent.enabled = false;
                        s.StuckSeconds += delta;
                        if (s.StuckSeconds >= 8f) RecoverAlienAtNest(actor, ref s);
                        Write(i, s);
                        continue;
                    }
                }
                if (stage == AlienStage.Eating)
                {
                    agent.isStopped = true; s.Remaining -= delta;
                    if (s.Remaining <= 0)
                    {
                        var bait = Read(s.Target); bait.Stage = 3; bait.Remaining = meatRespawnSeconds; Write(s.Target, bait);
                        s.Stage = (int)AlienStage.Wandering; s.Remaining = 0; s.Target = -1;
                        s.Returning = true; s.Fleeing = true; s.BaitCooldown = 3f;
                        s.ProgressPosition = actor.transform.position; s.StuckSeconds = 0f; s.TravelSeconds = 0f;
                        agent.isStopped = false;
                    }
                }
                else
                {
                    agent.isStopped = false;
                    if (stage == AlienStage.Wandering && s.BaitCooldown <= 0)
                    {
                        int bait = FindBait(i, s.Position);
                        if (bait >= 0)
                        { s.Stage = (int)AlienStage.Running; s.Target = bait; s.Fleeing = false; s.ProgressPosition = actor.transform.position;
                            s.StuckSeconds = 0; s.TravelSeconds = 0; }
                    }
                    if (s.Stage == (int)AlienStage.Running)
                    {
                        var bait = Read(s.Target);
                        s.TravelSeconds += delta;
                        if ((actor.transform.position - s.ProgressPosition).sqrMagnitude > .25f)
                        { s.ProgressPosition = actor.transform.position; s.StuckSeconds = 0; }
                        else s.StuckSeconds += delta;
                        bool blocked = s.StuckSeconds >= 8f || s.TravelSeconds >= 45f
                            || (!agent.pathPending && agent.hasPath && agent.pathStatus != NavMeshPathStatus.PathComplete);
                        if (bait.Stage != 2 || blocked)
                        {
                            s.Stage = 0; s.Target = -1; s.BaitCooldown = 8f; s.Returning = true;
                            s.ProgressPosition = actor.transform.position; s.StuckSeconds = 0f; s.TravelSeconds = 0f;
                            agent.ResetPath(); agent.speed = DifficultyScale;
                        }
                        else
                        {
                            agent.speed = 3.8f * DifficultyScale; agent.stoppingDistance = .65f;
                            if (!agent.pathPending && (!agent.hasPath || (agent.destination - bait.Position).sqrMagnitude > .04f))
                                agent.SetDestination(bait.Position);
                            if (!agent.pathPending && agent.pathStatus == NavMeshPathStatus.PathComplete
                                && (actor.transform.position - bait.Position).sqrMagnitude <= .85f * .85f)
                            {
                                agent.isStopped = true;
                                var facing = Vector3.ProjectOnPlane(bait.Position - actor.transform.position, Vector3.up);
                                if (facing.sqrMagnitude > .001f) actor.transform.rotation = Quaternion.LookRotation(facing);
                                s.Stage = (int)AlienStage.Eating; s.Remaining = eatingSeconds * DifficultyScale;
                            }
                        }
                    }
                    else
                    {
                        var home = actors[Mathf.Clamp(s.NestIndex, 0, AlienCount - 1)].Home;
                        agent.speed = (s.Fleeing ? 3.8f : 1f) * DifficultyScale; agent.stoppingDistance = .3f; s.Remaining -= delta;
                        if (s.Returning && (actor.transform.position - home).sqrMagnitude <= .6f * .6f)
                        { s.Returning = false; s.Fleeing = false; agent.speed = DifficultyScale; }
                        if (s.Returning || (actor.transform.position - home).sqrMagnitude > (roamRadius + 1f) * (roamRadius + 1f))
                        {
                            if (!agent.pathPending && (!agent.hasPath || (agent.destination - home).sqrMagnitude > 1f))
                                agent.SetDestination(home);
                        }
                        else if (s.Remaining <= 0 && (!agent.hasPath || agent.remainingDistance < .6f))
                        {
                            var offset = Random.insideUnitCircle * roamRadius;
                            if (NavMesh.SamplePosition(home + new Vector3(offset.x, 0, offset.y), out var hit, 2f, NavMesh.AllAreas))
                            {
                                var path = new NavMeshPath();
                                if (agent.CalculatePath(hit.position, path) && path.status == NavMeshPathStatus.PathComplete)
                                {
                                    bool local = true;
                                    foreach (var corner in path.corners)
                                        if ((corner - home).sqrMagnitude > (roamRadius + 1f) * (roamRadius + 1f)) local = false;
                                    if (local) agent.SetPath(path);
                                }
                            }
                            s.Remaining = Random.Range(2f, 4f);
                        }
                        bool shouldMove = s.Returning || (agent.hasPath && agent.remainingDistance > .6f);
                        if (shouldMove)
                        {
                            if ((actor.transform.position - s.ProgressPosition).sqrMagnitude > .25f)
                            { s.ProgressPosition = actor.transform.position; s.StuckSeconds = 0f; s.TravelSeconds = 0f; }
                            else s.StuckSeconds += delta;
                            if (s.StuckSeconds >= 8f)
                            {
                                s.StuckSeconds = 0f;
                                s.TravelSeconds += 1f;
                                if (s.TravelSeconds >= 2f) RecoverAlienAtNest(actor, ref s);
                                else { agent.ResetPath(); agent.SetDestination(home); }
                            }
                        }
                        else { s.ProgressPosition = actor.transform.position; s.StuckSeconds = 0f; }
                    }
                }
                s.Position = actor.transform.position; s.Rotation = actor.transform.rotation; Write(i, s);
            }
            for (int i = 0; i < furnaces.Length; i++)
            {
                var f = ReadFurnace(i); if (f.BurnRemaining <= 0) continue;
                f.BurnRemaining = Mathf.Max(0, f.BurnRemaining - delta);
                if (f.BurnRemaining <= 0)
                {
                    var a = Read(f.AlienSlot - 1); a.Stage = (int)AlienStage.Burned; Write(f.AlienSlot - 1, a);
                    f.AlienSlot = 0; f.Fuel = 0; f.BurnedCount++;
                    if (NetworkReady) Match.RecordHuntBurn(furnaces[i].transform.position); else _offlineBurned++;
                }
                WriteFurnace(i, f);
            }
            EnsureJerrycanSupply();
        }
        private void RecoverAlienAtNest(AlienHuntActor actor, ref HuntEntityState state)
        {
            var home = actors[Mathf.Clamp(state.NestIndex, 0, AlienCount - 1)].Home;
            if (!NavMesh.SamplePosition(home, out var nav, 2f, NavMesh.AllAreas)) return;
            var agent = actor.Agent;
            if (!agent.enabled)
            {
                actor.transform.position = nav.position;
                agent.enabled = true;
            }
            if (!agent.Warp(nav.position)) { agent.enabled = false; return; }
            agent.ResetPath();
            state.Position = nav.position; state.Rotation = actor.HomeRotation;
            state.Stage = (int)AlienStage.Wandering; state.Target = -1;
            state.Returning = false; state.Fleeing = false;
            state.ProgressPosition = nav.position; state.StuckSeconds = 0f; state.TravelSeconds = 0f;
            state.BaitCooldown = Mathf.Max(state.BaitCooldown, 2f);
        }
        private void EnsureJerrycanSupply()
        {
            int needed = AlienCount - Burned;
            if (needed <= 0) return;
            int available = 0;
            for (int i = 0; i < actors.Length; i++)
            {
                if (actors[i].Kind != HuntKind.Jerrycan) continue;
                var state = Read(i);
                if (state.Stage == 0 || state.Stage == 1) available++;
            }
            for (int i = 0; i < furnaces.Length; i++) available += ReadFurnace(i).Fuel;
            if (available >= needed) return;
            var reserves = new System.Collections.Generic.List<int>();
            for (int i = 0; i < actors.Length; i++)
                if (actors[i].Kind == HuntKind.Jerrycan &&
                    Read(i).Stage == 3 &&
                    Read(i).Remaining < 0f)
                {
                    reserves.Add(i);
                }
            while (available < needed && reserves.Count > 0)
            {
                int pick = Random.Range(0, reserves.Count);
                int index = reserves[pick]; reserves.RemoveAt(pick);
                var state = Read(index);
                state.Stage = 0; state.Position = actors[index].Home;
                state.Rotation = actors[index].HomeRotation; state.Remaining = 0f;
                Write(index, state);
                available++;
            }
        }
        private bool CanReturnToNests(Vector3 point)
        {
            if (!NavMesh.SamplePosition(point,out var nav,.3f,NavMesh.AllAreas)) return false;
            var path = new NavMeshPath();
            return NavMesh.CalculatePath(nav.position,actors[0].Home,NavMesh.AllAreas,path)
                && path.status == NavMeshPathStatus.PathComplete;
        }
        private void RecoverUnattendedItem(int index, ref HuntEntityState state, Vector3 position)
        {
            var kind = actors[index].Kind;
            state.Position = SafeRecoveryFloor(position, state.LastGroundPosition);
            if (kind == HuntKind.Alien && !CanReturnToNests(state.Position)) state.Position = state.LastGroundPosition;
            state.LastGroundPosition = state.Position;
            state.Carrier = PlayerRef.None;
            state.Stage = kind == HuntKind.Alien ? (int)AlienStage.Stunned : kind == HuntKind.Meat ? 2 : 0;
            state.Remaining = kind == HuntKind.Meat ? 120f :
                kind == HuntKind.Jerrycan ? droppedJerrycanRecoverySeconds : StunDuration;
        }

        private static Vector3 SafeRecoveryFloor(Vector3 position, Vector3 lastSafe)
        {
            // Prefer the nearby floor, keeping the last authoritative floor if the carrier disappears off-map.
            if (NavMesh.SamplePosition(position, out var hit, 4f, NavMesh.AllAreas)
                && Mathf.Abs(hit.position.y - position.y) < 3f) return hit.position;
            return lastSafe;
        }
        private int ChooseVacantNest(int alien, HuntEntityState state)
        {
            var choices = new System.Collections.Generic.List<int>();
            for (int nest = 0; nest < AlienCount; nest++)
            {
                if (nest == state.NestIndex) continue;
                bool occupied = false;
                for (int other = 0; other < AlienCount; other++)
                {
                    if (other == alien) continue;
                    var resident = Read(other);
                    // Captured aliens release their nest; walking/lured aliens reserve theirs.
                    if (resident.Stage < (int)AlienStage.Carried && resident.NestIndex == nest)
                    { occupied = true; break; }
                }
                if (occupied) continue;
                var path = new NavMeshPath();
                if (NavMesh.CalculatePath(state.Position, actors[nest].Home, NavMesh.AllAreas, path)
                    && path.status == NavMeshPathStatus.PathComplete) choices.Add(nest);
            }
            // If every other nest is occupied, return home rather than overlap another alien.
            return choices.Count > 0 ? choices[Random.Range(0, choices.Count)] : state.NestIndex;
        }
        private int FindBait(int alien, Vector3 position)
        {
            int best = -1; float distance = (baitRadius / DifficultyScale) * (baitRadius / DifficultyScale);
            for (int i = AlienCount; i < actors.Length; i++)
            {
                if (actors[i].Kind != HuntKind.Meat) continue;
                var bait = Read(i); float d = (position-bait.Position).sqrMagnitude;
                if (bait.Stage != 2 || d >= distance || IsBaitClaimed(i)) continue;
                var path = new NavMeshPath();
                if (!actors[alien].Agent.CalculatePath(bait.Position, path) || path.status != NavMeshPathStatus.PathComplete) continue;
                distance = d; best = i;
            }
            return best;
        }
        public static bool TryDescribe(out string title, out string detail, out float progress)
        {
            title = detail = ""; progress = 0;
            var m = Instance; if (!m) return false;
            title = GameLanguage.Choose("Thanh trừng Alien non", "Purge juvenile aliens") + $" · {m.Burned}/{AlienCount}";
            detail = m.Completed
                ? m.Burned >= AlienCount
                    ? GameLanguage.Choose("Đã tiêu diệt đủ 9 Alien non", "All 9 juvenile aliens purged")
                    : GameLanguage.Choose("Nhiệm vụ kết thúc", "Mission ended")
                : GameLanguage.Choose(
                    "Đặt thịt [G] → Bắt Alien khi đang ăn [E] → Mang tới lò đốt\nĐổ nhiên liệu [E] · Đặt Alien [E] · Châm lửa [E]",
                    "Place meat [G] → Catch an alien while it eats [E] → Carry it to the furnace\nAdd fuel [E] · Load the alien [E] · Light the furnace [E]");
            if(m.NetworkReady && !m.Completed)
            {
                var match=m.Match;
                string mood = match.PurgeMood switch
                {
                    PurgeBossMood.Hunting => GameLanguage.Choose("LIZARD ĐANG SĂN", "LIZARD IS HUNTING"),
                    PurgeBossMood.Warning => GameLanguage.Choose("CẢNH BÁO: LIZARD SẮP SĂN", "WARNING: LIZARD WILL HUNT SOON"),
                    PurgeBossMood.Staggered => GameLanguage.Choose("LIZARD BỊ UV KHỐNG CHẾ", "LIZARD STAGGERED BY UV"),
                    _ => GameLanguage.Choose("LIZARD TẠM BÌNH TĨNH", "LIZARD IS CALM")
                };
                detail += "\n" + mood;
                if (m.showPurgeDiagnostics)
                    detail += " | UV: " + match.PurgeStaggers + "/" + match.PurgeStaggersRequired;
                if (match.PurgeCoopAidEnabled)
                    detail += " | " + GameLanguage.Choose("Sơ cứu", "First aid") + $": {match.PurgeAidAvailable}/9";
            }
            string alienHint = m.DescribeAlienHint();
            if (alienHint.Length > 0) detail = alienHint + "\n" + detail;
            if (Time.unscaledTime < m._dropHintUntil)
                detail = GameLanguage.Choose("Không thể đặt Alien ở đây. Hãy tìm mặt đất có lối về khu vực ổ trứng.",
                    "Cannot place the alien here. Find ground connected to the nesting area.");
            detail = detail.Replace("[E]", "[" + InteractKey + "]");
            progress = m.Burned / 9f; return true;
        }
    }
}
