using Fusion;
using UnityEngine;
using EchoProtocol.Networking.Authority;

namespace EchoProtocol.Networking
{
    public enum NetworkDoorJammerState
    {
        NotDeployed = 0,
        Active = 1,
        Destroyed = 2,
    }

    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkTransform))]
    public sealed class NetworkDoorJammer :
        NetworkBehaviour,
        INetworkTraversalBlocker
    {
        private const float SpawnVisualGraceSeconds = 3f;
        public const float ActiveLifetimeSeconds = 10f;

        [SerializeField, Min(0.01f)] private float _breakDurationSeconds = 3f;
        [SerializeField] private Collider _blockingCollider;
        [SerializeField] private Transform _visualRoot;
        [SerializeField] private AudioClip _breakClip;

        [Networked, OnChangedRender(nameof(ApplyReplicatedState))]
        public NetworkDoorJammerState State { get; private set; }

        [Networked] public NetworkId DoorId { get; private set; }
        [Networked] private TickTimer ExpirationTimer { get; set; }

        private NetworkDoorJammerState _offlineState = NetworkDoorJammerState.NotDeployed;
        private float _offlineExpiresAt;
        private bool _forceActivePresentation;
        private float _spawnVisualGraceUntil;

        public bool IsActive => Object != null && Object.IsValid
            ? State == NetworkDoorJammerState.Active
            : _offlineState == NetworkDoorJammerState.Active;
        public bool BlocksTraversal => IsActive;
        public float BreakDurationSeconds => RemoteFixedBalanceSnapshot.GameplayValue("doorJammerBreakSeconds", _breakDurationSeconds);
        public bool IsFreeStanding =>
            IsActive && !DoorId.IsValid;

        // Authority-only provenance; observing a deployment never changes its gameplay lifetime.
        public string V02Occurrence { get; private set; } = string.Empty;
        public long V02DeploymentTick { get; private set; }
        public System.Guid V02DeploymentMatch { get; private set; }
        public System.Guid V02DeployerUser { get; private set; }
        public string V02DeploymentPhase { get; private set; } = string.Empty;
        public bool V02ColliderBlocking => _blockingCollider != null && _blockingCollider.gameObject.activeInHierarchy && _blockingCollider.enabled && !_blockingCollider.isTrigger;
        public void RecordV02Deployment(PlayerRef player, string occurrence)
        {
            if (Object == null || !Object.IsValid || !Object.HasStateAuthority || !IsActive || V02Occurrence.Length != 0) return;
            var authority = EchoProtocol.Networking.Authority.MatchAuthorityRuntime.Instance;
            if (authority == null || !authority.V02CollectToolOutcomes || !authority.TryResolveVerifiedBackendUserId(player, out var identity) ||
                !System.Guid.TryParse(identity, out var user)) return;
            V02Occurrence = occurrence; V02DeploymentTick = Runner.Tick.Raw;
            V02DeploymentMatch = authority.MatchId; V02DeployerUser = user; V02DeploymentPhase = authority.V02CurrentSourcePhase;
        }

        public void InitializeOffline()
        {
            if (_offlineState == NetworkDoorJammerState.Active) return;
            _offlineState = NetworkDoorJammerState.Active;
            _offlineExpiresAt = Time.time + ActiveLifetimeSeconds;
            if (_blockingCollider != null)
            {
                _blockingCollider.enabled = true;
                _blockingCollider.isTrigger = false;
            }

            if (_visualRoot != null)
            {
                _visualRoot.gameObject.SetActive(true);
            }
        }

        public override void Spawned()
        {
            _spawnVisualGraceUntil = Time.unscaledTime + SpawnVisualGraceSeconds;

            if (Object.HasStateAuthority && !global::EchoProtocol.Networking.NetworkBootstrap.IsHostMigrationResumeActive)
            {
                State = NetworkDoorJammerState.NotDeployed;
                DoorId = default;
                ExpirationTimer = TickTimer.None;
            }

            ApplyReplicatedState();
        }

        public void ForceActivePresentation()
        {
            if (State == NetworkDoorJammerState.Destroyed)
            {
                return;
            }

            _forceActivePresentation = true;
            ApplyReplicatedState();
        }

        public void ClearForcedPresentation()
        {
            _forceActivePresentation = false;
            _spawnVisualGraceUntil = 0f;
            ApplyReplicatedState();
        }

        public bool InitializeAuthoritative(NetworkId doorId)
        {
            if (!Object.HasStateAuthority || !doorId.IsValid)
            {
                return false;
            }

            switch (State)
            {
                case NetworkDoorJammerState.NotDeployed:
                    DoorId = doorId;
                    ActivateAuthoritative();
                    return true;
                case NetworkDoorJammerState.Active:
                    return DoorId == doorId;
                case NetworkDoorJammerState.Destroyed:
                default:
                    return false;
            }
        }

        public bool InitializeFreeStandingAuthoritative()
        {
            if (Object == null
                || !Object.IsValid
                || !Object.HasStateAuthority)
            {
                return false;
            }

            if (State == NetworkDoorJammerState.Active)
            {
                return !DoorId.IsValid;
            }

            if (State != NetworkDoorJammerState.NotDeployed)
            {
                return false;
            }

            DoorId = default;
            ActivateAuthoritative();
            return true;
        }

        private void ActivateAuthoritative()
        {
            State = NetworkDoorJammerState.Active;
            ExpirationTimer = TickTimer.CreateFromSeconds(Runner, ActiveLifetimeSeconds);
            ApplyReplicatedState();
        }

        public bool CompleteBreakAuthoritative()
        {
            return TryDestroyAuthoritative();
        }

        internal void RestoreDoorReference(NetworkId doorId)
        {
            if (Object.HasStateAuthority) DoorId = doorId;
        }

        public void EnsureVisualActive()
        {
            if (_visualRoot != null && IsVisuallyActive)
            {
                if (!_visualRoot.gameObject.activeSelf)
                {
                    _visualRoot.gameObject.SetActive(true);
                }
            }
        }

        public override void FixedUpdateNetwork()
        {
            if (Object.HasStateAuthority && State == NetworkDoorJammerState.Active && ExpirationTimer.Expired(Runner))
            {
                DeactivateAuthoritative(false);
                Runner.Despawn(Object);
                return;
            }
            ApplyReplicatedState();
        }

        private void Update()
        {
            if ((Object == null || !Object.IsValid) && _offlineState == NetworkDoorJammerState.Active && Time.time >= _offlineExpiresAt)
            {
                _offlineState = NetworkDoorJammerState.Destroyed;
                if (_blockingCollider != null) _blockingCollider.enabled = false;
                if (_visualRoot != null) _visualRoot.gameObject.SetActive(false);
                Destroy(gameObject);
            }
        }

        public override void Render()
        {
            ApplyReplicatedState();
        }

        public bool TryDestroyAuthoritative()
        {
            if (Object == null || !Object.IsValid)
            {
                if (_offlineState == NetworkDoorJammerState.Destroyed) return true;
                _offlineState = NetworkDoorJammerState.Destroyed;
                _forceActivePresentation = false;
                _spawnVisualGraceUntil = 0f;
                if (_blockingCollider != null) _blockingCollider.enabled = false;
                if (_visualRoot != null) _visualRoot.gameObject.SetActive(false);
                if (_breakClip != null) AudioSource.PlayClipAtPoint(_breakClip, transform.position);
                return true;
            }
            if (!Object.HasStateAuthority)
            {
                return false;
            }

            DeactivateAuthoritative(true);
            return true;
        }

        private void DeactivateAuthoritative(bool playBreakAudio)
        {
            if (State != NetworkDoorJammerState.Destroyed)
            {
                _forceActivePresentation = false;
                _spawnVisualGraceUntil = 0f;
                State = NetworkDoorJammerState.Destroyed;
                ExpirationTimer = TickTimer.None;
                ApplyReplicatedState();
                if (playBreakAudio) RpcPlayBreakAudio();
            }

            TryReconcileDoorRelationAuthoritative();
        }

        [Rpc(RpcSources.StateAuthority, RpcTargets.All)]
        private void RpcPlayBreakAudio()
        {
            if (_breakClip != null)
            {
                AudioSource.PlayClipAtPoint(_breakClip, transform.position);
            }
            else EchoProtocol.Audio.GameAudioRuntime.AtPoint("power_puzzle/electrical_sparks", transform.position);
        }

        private void TryReconcileDoorRelationAuthoritative()
        {
            if (!DoorId.IsValid
                || Runner == null
                || !Runner.TryFindObject(DoorId, out var doorObject)
                || doorObject == null
                || !doorObject.TryGetComponent<NetworkSlidingDoor>(out var slidingDoor))
            {
                return;
            }

            slidingDoor.TryClearJammerAuthoritative(this);
        }

        private void ApplyReplicatedState()
        {
            if (State == NetworkDoorJammerState.Destroyed)
            {
                _forceActivePresentation = false;
                _spawnVisualGraceUntil = 0f;
            }
            else if (State == NetworkDoorJammerState.Active)
            {
                _spawnVisualGraceUntil = 0f;
            }

            if (_blockingCollider != null)
            {
                _blockingCollider.enabled = BlocksTraversal;
                _blockingCollider.isTrigger = false;
            }

            if (_visualRoot != null)
            {
                bool visible = IsVisuallyActive;

                if (_visualRoot.gameObject.activeSelf != visible)
                {
                    _visualRoot.gameObject.SetActive(visible);
                }

                if (visible)
                {
                    foreach (var renderer
                             in _visualRoot.GetComponentsInChildren<Renderer>(true))
                    {
                        if (renderer != null)
                        {
                            renderer.enabled = true;
                        }
                    }
                }
            }
        }

        private bool IsVisuallyActive =>
            State != NetworkDoorJammerState.Destroyed;

        private void OnValidate()
        {
            _breakDurationSeconds = Mathf.Max(0.01f, _breakDurationSeconds);
        }
    }
}
