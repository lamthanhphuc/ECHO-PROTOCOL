using System;
using System.Collections.Generic;
using System.Linq;
using EchoProtocol.AI.Common.AED;
using EchoProtocol.Networking;
using EchoProtocol.Networking.Authority;
using EchoProtocol.Tools.Scanner;
using Fusion;
using UnityEngine;

namespace EchoProtocol.TeamTools
{
    public static partial class TeamToolWorldSpawn
    {
        private static readonly int[] RequiredToolIds =
        {
            LobbyPlayerState.FieldScannerToolId,
            LobbyPlayerState.NoiseMakerToolId,
            LobbyPlayerState.FirstAidKitToolId,
            LobbyPlayerState.DoorJammerToolId,
            LobbyPlayerState.CoreStabilizerToolId,
        };

        private static readonly int[] AEDSupportIds =
        {
            LobbyPlayerState.FirstAidKitToolId,
            LobbyPlayerState.NoiseMakerToolId,
            LobbyPlayerState.DoorJammerToolId,
        };

        public const int RequiredToolCountPerZone = 5;

        public static bool TryBuildResearchPreview(
            TeamToolPickupCatalog catalog,
            AEDResourceProposalV1 proposal,
            Vector3[] zoneEntryPositions,
            float minimumSpacing,
            out IReadOnlyList<AEDResourcePlacementReceiptV1> receipts,
            string requiredScenePath = null)
        {
            receipts = Array.Empty<AEDResourcePlacementReceiptV1>();
            if (catalog == null || proposal == null ||
                !AEDResourceDirectorV1.ValidateFairness(proposal) ||
                zoneEntryPositions == null || zoneEntryPositions.Length != 3)
                return false;

            var points = UnityEngine.Object.FindObjectsByType<TeamToolSpawnPoint>(FindObjectsInactive.Exclude);
            var candidates = new List<AEDResourceSpawnCandidateV1>();
            int rejectedNavMesh = 0;
            int rejectedNearby = 0;
            int rejectedCatalog = 0;
            foreach (var point in points)
            {
                if (point == null)
                    continue;

                if (!string.IsNullOrWhiteSpace(requiredScenePath) &&
                    !string.Equals(point.gameObject.scene.path,
                        requiredScenePath, StringComparison.Ordinal))
                    continue;

                int zone = (int)point.Zone;
                if (zone < 1 || zone > 3) return false;
                if (!point.TryGetReachablePosition(
                    zoneEntryPositions[zone - 1],
                    out var position,
                    out var pathDistance))
                {
                    rejectedNavMesh++;
                    continue;
                }

                if (HasNearbyWorldTeamTool(position, minimumSpacing))
                {
                    rejectedNearby++;
                    continue;
                }

                var allowed = AEDResourceToolIdsV1.All
                    .Where(id => point.Allows(id) && IsCorrectTool(catalog.GetPrefab(id), id))
                    .ToArray();
                if (allowed.Length == 0)
                {
                    rejectedCatalog++;
                    continue;
                }

                candidates.Add(new AEDResourceSpawnCandidateV1
                {
                    PointId = BuildResearchPointId(point.transform), Zone = zone,
                    RoomId = point.RoomId, AllowedToolIds = allowed,
                    NavMeshReachable = true, PathDistanceFromZoneEntry = pathDistance,
                    X = position.x, Y = position.y, Z = position.z
                });
            }

            bool success = AEDResourcePlacementV1.TryPlan(
                proposal,
                candidates,
                minimumSpacing,
                out receipts);

            if (!success)
            {
                Debug.LogWarning(
                    $"[AED_P5_6] Preview FAILED " +
                    $"points={points.Length} " +
                    $"eligible={candidates.Count} " +
                    $"navRejected={rejectedNavMesh} " +
                    $"nearbyRejected={rejectedNearby} " +
                    $"catalogRejected={rejectedCatalog}");

                for (int zone = 1; zone <= 3; zone++)
                {
                    int currentZone = zone;
                    var zoneCandidates = candidates
                        .Where(p => p.Zone == currentZone)
                        .ToArray();

                    Debug.LogWarning(
                        $"[AED_P5_6] Zone{zone} " +
                        $"candidates={zoneCandidates.Length} " +
                        $"scanner={zoneCandidates.Count(p => p.AllowedToolIds.Contains(AEDResourceToolIdsV1.Scanner))} " +
                        $"firstAid={zoneCandidates.Count(p => p.AllowedToolIds.Contains(AEDResourceToolIdsV1.FirstAid))} " +
                        $"noise={zoneCandidates.Count(p => p.AllowedToolIds.Contains(AEDResourceToolIdsV1.NoiseMaker))} " +
                        $"jammer={zoneCandidates.Count(p => p.AllowedToolIds.Contains(AEDResourceToolIdsV1.DoorJammer))} " +
                        $"core={zoneCandidates.Count(p => p.AllowedToolIds.Contains(AEDResourceToolIdsV1.CoreStabilizer))}");
                }
            }

            return success;
        }

        private static string BuildResearchPointId(Transform point)
        {
            var parts = new Stack<string>();
            for (var current = point; current != null; current = current.parent)
                parts.Push($"{current.name}:{current.GetSiblingIndex()}");
            return point.gameObject.scene.path + "/" + string.Join("/", parts);
        }

        private readonly struct SpawnPlan
        {
            public SpawnPlan(
                TeamToolSpawnPoint point,
                Vector3 position,
                NetworkObject prefab,
                int toolId)
            {
                Point = point;
                Position = position;
                Prefab = prefab;
                ToolId = toolId;
            }

            public TeamToolSpawnPoint Point { get; }

            public Vector3 Position { get; }

            public NetworkObject Prefab { get; }

            public int ToolId { get; }
        }

        public static bool TrySpawnInitial(
            NetworkRunner runner,
            TeamToolPickupCatalog catalog,
            int zone1Count,
            int zone2Count,
            int zone3Count,
            float minimumSpacing,
            bool useAEDSupportPool = false,
            bool allowOptionalShortfall = false)
        {
            if (runner == null
                || catalog == null
                || !runner.IsServer)
            {
                return false;
            }

            TeamToolSpawnPoint[] points =
                UnityEngine.Object.FindObjectsByType<
                    TeamToolSpawnPoint>(
                    FindObjectsInactive.Exclude);

            int resolvedZone1Count =
                Mathf.Max(
                    RequiredToolCountPerZone,
                    zone1Count);

            int resolvedZone2Count =
                Mathf.Max(
                    RequiredToolCountPerZone,
                    zone2Count);

            int resolvedZone3Count =
                Mathf.Max(
                    RequiredToolCountPerZone,
                    zone3Count);

            if (!TryBuildZonePlan(
                    catalog,
                    points,
                    TeamToolSpawnZone.Zone1,
                    resolvedZone1Count,
                    minimumSpacing,
                    useAEDSupportPool,
                    out var zone1Plans,
                    allowOptionalShortfall))
            {
                Debug.LogError(
                    "[TeamToolWorldSpawn] " +
                    "Zone1 planning failed. " +
                    "No runtime Team Tools were spawned.");

                return false;
            }

            if (!TryBuildZonePlan(
                    catalog,
                    points,
                    TeamToolSpawnZone.Zone2,
                    resolvedZone2Count,
                    minimumSpacing,
                    useAEDSupportPool,
                    out var zone2Plans,
                    allowOptionalShortfall))
            {
                Debug.LogError(
                    "[TeamToolWorldSpawn] " +
                    "Zone2 planning failed. " +
                    "No runtime Team Tools were spawned.");

                return false;
            }

            if (!TryBuildZonePlan(
                    catalog,
                    points,
                    TeamToolSpawnZone.Zone3,
                    resolvedZone3Count,
                    minimumSpacing,
                    useAEDSupportPool,
                    out var zone3Plans,
                    allowOptionalShortfall))
            {
                Debug.LogError(
                    "[TeamToolWorldSpawn] " +
                    "Zone3 planning failed. " +
                    "No runtime Team Tools were spawned.");

                return false;
            }

            var completePlan =
                new List<SpawnPlan>(
                    zone1Plans.Count
                    + zone2Plans.Count
                    + zone3Plans.Count);

            completePlan.AddRange(zone1Plans);
            completePlan.AddRange(zone2Plans);
            completePlan.AddRange(zone3Plans);

            var spawnedObjects =
                new List<NetworkObject>(
                    completePlan.Count);

            for (int i = 0;
                 i < completePlan.Count;
                 i++)
            {
                SpawnPlan plan =
                    completePlan[i];

                NetworkObject spawned =
                    SpawnPlannedTool(
                        runner,
                        plan);

                if (spawned != null)
                {
                    spawnedObjects.Add(spawned);
                    continue;
                }

                RollbackSpawned(
                    runner,
                    spawnedObjects);

                Debug.LogError(
                    "[TeamToolWorldSpawn] " +
                    $"Batch spawn failed at " +
                    $"toolId={plan.ToolId}, " +
                    $"zone={plan.Point.Zone}, " +
                    $"room={plan.Point.RoomId}. " +
                    "All runtime Team Tools " +
                    "were rolled back.");

                return false;
            }

            var authority = MatchAuthorityRuntime.Instance;
            if (authority != null)
            {
                for (int i = 0; i < spawnedObjects.Count; i++)
                {
                    var spawned = spawnedObjects[i];
                    if (spawned == null || !spawned.Id.IsValid) continue;
                    authority.RecordPhase8ToolSpawn(
                        spawned.Id,
                        completePlan[i].ToolId,
                        (int)completePlan[i].Point.Zone,
                        runner.Tick.Raw);
                }
            }

            return true;
        }

        private static bool TryBuildZonePlan(
            TeamToolPickupCatalog catalog,
            TeamToolSpawnPoint[] points,
            TeamToolSpawnZone zone,
            int targetCount,
            float spacing,
            bool useAEDSupportPool,
            out List<SpawnPlan> plans,
            bool allowOptionalShortfall = false)
        {
            plans =
                new List<SpawnPlan>(
                    targetCount);

            var usedPoints =
                new HashSet<TeamToolSpawnPoint>();

            var positions =
                new List<Vector3>();

            var roomUseCount =
                new Dictionary<int, int>();

            var required =
                new List<int>(
                    RequiredToolIds);

            if (!EchoProtocol.UI.LobbyGameplaySettings.Enabled("medkits"))
                required.Remove(LobbyPlayerState.FirstAidKitToolId);

            Shuffle(required);

            for (int i = 0;
                 i < required.Count;
                 i++)
            {
                int toolId =
                    required[i];

                if (!TryPlanTool(
                        catalog,
                        points,
                        zone,
                        toolId,
                        usedPoints,
                        positions,
                        roomUseCount,
                        spacing,
                        out var plan))
                {
                    Debug.LogError(
                        "[TeamToolWorldSpawn] " +
                        $"{zone} cannot plan " +
                        $"required toolId={toolId}.");

                    plans.Clear();
                    return false;
                }

                plans.Add(plan);
            }

            while (plans.Count < targetCount)
            {
                var extras =
                    new List<int>(
                        useAEDSupportPool ? AEDSupportIds : RequiredToolIds);

                if (!EchoProtocol.UI.LobbyGameplaySettings.Enabled("medkits"))
                    extras.Remove(LobbyPlayerState.FirstAidKitToolId);

                Shuffle(extras);

                bool added = false;

                for (int i = 0;
                     i < extras.Count;
                     i++)
                {
                    int toolId =
                        extras[i];

                    if (!TryPlanTool(
                            catalog,
                            points,
                            zone,
                            toolId,
                            usedPoints,
                            positions,
                            roomUseCount,
                            spacing,
                            out var plan))
                    {
                        continue;
                    }

                    plans.Add(plan);
                    added = true;
                    break;
                }

                if (added)
                {
                    continue;
                }

                // An optional AED support item must never invalidate the
                // guaranteed five tools or roll back a whole zone spawn.
                if (useAEDSupportPool || allowOptionalShortfall)
                {
                    Debug.LogWarning("[TeamToolWorldSpawn] Optional slots unavailable; retaining required tools.");
                    return plans.Count >= RequiredToolCountPerZone;
                }

                Debug.LogError(
                    "[TeamToolWorldSpawn] " +
                    $"{zone} planned " +
                    $"{plans.Count}/{targetCount} " +
                    "Team Tools.");

                plans.Clear();
                return false;
            }

            return plans.Count == targetCount;
        }

        internal static int MaintainZoneMedkits(NetworkRunner runner, TeamToolPickupCatalog catalog,
            int zone, int targetCount, int maximumSpawns, float spacing, NetworkArray<int> recentSpawns)
        {
            const int toolId = LobbyPlayerState.FirstAidKitToolId;
            if (catalog == null || !EchoProtocol.AI.AED.AEDV02SceneSource.TryLoad(out var manifest, out _) ||
                !UnityEngine.SceneManagement.SceneManager.GetSceneByPath(manifest.ScenePath).isLoaded)
                return -1;

            var markers = manifest.Markers.Select((marker, index) => (Marker: marker, Id: index + 1))
                .Where(x => x.Marker.Kind == "TOOL" && x.Marker.Zone == zone && x.Marker.AllowedToolIds.Contains(toolId))
                .ToDictionary(x => x.Marker.Id, StringComparer.Ordinal);
            var existingMedkits = UnityEngine.Object.FindObjectsByType<NetworkTeamToolPickup>(FindObjectsInactive.Exclude)
                .Where(pickup => pickup.Runner == runner && pickup.Object != null && pickup.Object.IsValid &&
                    pickup.ToolId == toolId && pickup.IsAvailableWorldSource && !pickup.MonsterToolCarrierId.IsValid &&
                    markers.ContainsKey(pickup.V02SourceMarkerId ?? EchoProtocol.AI.AED.AEDV02SceneSource.MarkerId(pickup.transform))).ToArray();
            int available = existingMedkits.Length;
            if (available >= targetCount || maximumSpawns == 0) return available;
            var entry = manifest.Markers.SingleOrDefault(x => x.Id == $"Z{zone}_ENTRY");
            if (entry == null || !EchoProtocol.AI.AED.AEDV02SceneSource.TryGetDoorSources(runner, NetworkMatchState.Instance, out var doors))
                return available;
            var entryPosition = new Vector3((float)entry.X, (float)entry.Y, (float)entry.Z);

            var pointMarkers = UnityEngine.Object.FindObjectsByType<TeamToolSpawnPoint>(FindObjectsInactive.Exclude)
                .Where(point => point.gameObject.scene.path == manifest.ScenePath && point.Zone == (TeamToolSpawnZone)zone)
                .Select(point => (Point: point, Id: EchoProtocol.AI.AED.AEDV02SceneSource.MarkerId(point.transform)))
                .Where(x => markers.ContainsKey(x.Id))
                .ToDictionary(x => x.Point, x => markers[x.Id]);
            var points = pointMarkers.Where(x =>
                {
                    var point = x.Key;
                    var marker = x.Value.Marker;
                    return point.TryGetSpawnPosition(out var position) &&
                        manifest.TryIsInsideSafeRoom(marker.X, marker.Y, marker.Z, out var markerInside) && !markerInside &&
                        manifest.TryIsInsideSafeRoom(position.x, position.y, position.z, out var positionInside) && !positionInside &&
                        Math.Pow(position.x - marker.X, 2) + Math.Pow(position.z - marker.Z, 2) <= .75 * .75 &&
                        Math.Abs(position.y - marker.Y) <= 1 &&
                        TryV02EntryPath(entryPosition, position, out var path) &&
                        manifest.TryValidatePlacementPath(path, doors, out _);
                }).Select(x => x.Key).ToArray();
            var usedPoints = new HashSet<TeamToolSpawnPoint>();
            var positions = existingMedkits.Select(pickup => pickup.transform.position).ToList();
            var roomUse = new Dictionary<int, int>();
            var medkitMarkers = existingMedkits.ToLookup(pickup =>
                pickup.V02SourceMarkerId ?? EchoProtocol.AI.AED.AEDV02SceneSource.MarkerId(pickup.transform));
            foreach (var entryPoint in pointMarkers)
            {
                var point = entryPoint.Key;
                int existingInRoom = medkitMarkers[entryPoint.Value.Marker.Id].Count();
                if (existingInRoom == 0) continue;
                roomUse.TryGetValue(point.RoomId, out int count);
                roomUse[point.RoomId] = count + existingInRoom;
                usedPoints.Add(point);
            }
            // Medkit replenishment shares the route with regular tools. Use a separate clearance
            // so tools in adjacent rooms don't exclude most of the medkit points.
            float medkitSpacing = Mathf.Clamp(spacing, 1f, 2f);
            int historyStart = (zone - 1) * targetCount;
            for (int i = 0; i < maximumSpawns && available < targetCount; i++)
            {
                if (!TryPlanTool(catalog, points, (TeamToolSpawnZone)zone, toolId, usedPoints, positions, roomUse,
                    medkitSpacing, out var plan, point => MedkitSpawnRecency(recentSpawns, historyStart, targetCount, pointMarkers[point].Id)))
                    break;
                var spawned = SpawnPlannedTool(runner, plan);
                if (spawned == null) break;
                RememberMedkitSpawn(recentSpawns, historyStart, targetCount, pointMarkers[plan.Point].Id);
                MatchAuthorityRuntime.Instance.RecordPhase8ToolSpawn(spawned.Id, toolId, zone, runner.Tick.Raw, medkitSupply: true);
                available++;
            }
            return available;
        }

        private static int MedkitSpawnRecency(NetworkArray<int> history, int start, int length, int marker)
        {
            for (int i = 0; i < length; i++)
                if (history.Get(start + i) == marker) return length - i;
            return 0;
        }

        private static void RememberMedkitSpawn(NetworkArray<int> history, int start, int length, int marker)
        {
            int last = 0;
            while (last < length - 1 && history.Get(start + last) != marker) last++;
            for (int i = last; i > 0; i--)
                history.Set(start + i, history.Get(start + i - 1));
            history.Set(start, marker);
        }

        private static bool TryPlanTool(
            TeamToolPickupCatalog catalog,
            TeamToolSpawnPoint[] points,
            TeamToolSpawnZone zone,
            int toolId,
            HashSet<TeamToolSpawnPoint> usedPoints,
            List<Vector3> positions,
            Dictionary<int, int> roomUseCount,
            float spacing,
            out SpawnPlan plan,
            Func<TeamToolSpawnPoint, int> spawnRecency = null)
        {
            plan = default;

            NetworkObject prefab =
                catalog.GetPrefab(toolId);

            if (!IsCorrectTool(
                    prefab,
                    toolId))
            {
                return false;
            }

            var candidates =
                new List<TeamToolSpawnPoint>();

            int minimumRoomUse =
                int.MaxValue;
            int minimumRecency = int.MaxValue;

            for (int i = 0;
                 i < points.Length;
                 i++)
            {
                TeamToolSpawnPoint point =
                    points[i];

                if (point == null
                    || point.Zone != zone
                    || point.RoomId <= 0
                    || usedPoints.Contains(point)
                    || !point.Allows(toolId)
                    || !point.TryGetSpawnPosition(
                        out Vector3 position)
                    || !IsFarEnough(
                        position,
                        positions,
                        spacing)
                    || HasNearbyWorldTeamTool(
                        position,
                        spacing))
                {
                    continue;
                }

                roomUseCount.TryGetValue(
                    point.RoomId,
                    out int count);

                int recency = spawnRecency?.Invoke(point) ?? 0;
                if (recency < minimumRecency || recency == minimumRecency && count < minimumRoomUse)
                {
                    minimumRecency = recency;
                    minimumRoomUse = count;
                    candidates.Clear();
                }

                if (recency == minimumRecency && count == minimumRoomUse)
                {
                    candidates.Add(point);
                }
            }

            while (candidates.Count > 0)
            {
                int index =
                    UnityEngine.Random.Range(
                        0,
                        candidates.Count);

                TeamToolSpawnPoint point =
                    candidates[index];

                candidates.RemoveAt(index);

                if (!point.TryGetSpawnPosition(
                        out Vector3 position))
                {
                    continue;
                }

                usedPoints.Add(point);
                positions.Add(position);

                roomUseCount.TryGetValue(
                    point.RoomId,
                    out int roomCount);

                roomUseCount[point.RoomId] =
                    roomCount + 1;

                plan =
                    new SpawnPlan(
                        point,
                        position,
                        prefab,
                        toolId);

                return true;
            }

            return false;
        }

        private static NetworkObject
            SpawnPlannedTool(
                NetworkRunner runner,
                SpawnPlan plan)
        {
            Quaternion rotation =
                plan.ToolId ==
                LobbyPlayerState.FieldScannerToolId
                    ? Quaternion.Euler(
                        90f,
                        plan.Point.transform
                            .eulerAngles.y,
                        0f)
                    : plan.Point.transform.rotation;

            NetworkObject spawned =
                runner.Spawn(
                    plan.Prefab,
                    plan.Position,
                    rotation);

            if (spawned == null)
            {
                return null;
            }

            if (IsCorrectTool(
                    spawned,
                    plan.ToolId))
            {
                if (spawned.TryGetComponent<NetworkInteractable>(out var pickup))
                    pickup.BindV02SpawnMarker(EchoProtocol.AI.AED.AEDV02SceneSource.MarkerId(plan.Point.transform));
                return spawned;
            }

            runner.Despawn(spawned);
            return null;
        }

        private static void RollbackSpawned(
            NetworkRunner runner,
            List<NetworkObject> spawnedObjects)
        {
            for (int i =
                     spawnedObjects.Count - 1;
                 i >= 0;
                 i--)
            {
                NetworkObject spawned =
                    spawnedObjects[i];

                if (spawned == null
                    || spawned.Runner != runner)
                {
                    continue;
                }

                runner.Despawn(spawned);
            }

            spawnedObjects.Clear();
        }

        private static bool IsCorrectTool(
            NetworkObject prefab,
            int toolId)
        {
            if (prefab == null)
            {
                return false;
            }

            if (prefab.TryGetComponent<
                    NetworkTeamToolPickup>(
                    out var teamTool))
            {
                return teamTool.ToolId ==
                    toolId;
            }

            return prefab.TryGetComponent<
                       NetworkToolPickup>(
                       out var tool)
                   && tool.ToolId ==
                   toolId;
        }

        private static bool IsFarEnough(
            Vector3 position,
            List<Vector3> positions,
            float spacing)
        {
            float sqrSpacing =
                spacing * spacing;

            for (int i = 0;
                 i < positions.Count;
                 i++)
            {
                if ((positions[i]
                     - position)
                    .sqrMagnitude
                    < sqrSpacing)
                {
                    return false;
                }
            }

            return true;
        }

        private static bool
            HasNearbyWorldTeamTool(
                Vector3 position,
                float radius)
        {
            if (radius <= 0f)
            {
                return false;
            }

            Collider[] colliders =
                Physics.OverlapSphere(
                    position,
                    radius,
                    Physics.AllLayers,
                    QueryTriggerInteraction.Collide);

            for (int i = 0;
                 i < colliders.Length;
                 i++)
            {
                Collider collider =
                    colliders[i];

                if (collider == null)
                {
                    continue;
                }

                if (collider.GetComponentInParent<
                        NetworkTeamToolPickup>()
                    != null)
                {
                    return true;
                }

                if (collider.GetComponentInParent<
                        NetworkToolPickup>()
                    != null)
                {
                    return true;
                }
            }

            return false;
        }

        private static void Shuffle(
            List<int> values)
        {
            for (int i =
                     values.Count - 1;
                 i > 0;
                 i--)
            {
                int swap =
                    UnityEngine.Random.Range(
                        0,
                        i + 1);

                (values[i], values[swap]) =
                    (values[swap], values[i]);
            }
        }
    }
}
