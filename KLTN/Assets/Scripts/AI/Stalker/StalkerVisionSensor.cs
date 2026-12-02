using System;
using System.Collections.Generic;
using UnityEngine;

namespace EchoProtocol.AI.Stalker
{
    public sealed class StalkerVisionSensor : MonoBehaviour
    {
        [SerializeField] private Transform visionOrigin;
        [SerializeField] private Transform candidate;
        [SerializeField] private float visionDistance = 40f;
        [SerializeField] private float visionAngle = 140f;
        [SerializeField] private LayerMask losBlockerMask = Physics.DefaultRaycastLayers;

        [Header("Debug Runtime")]
        [SerializeField] private bool isCandidateVisible;
        [SerializeField] private Vector3 lastObservedPosition;
        private Transform temporaryCandidate;
        private UnityEngine.Object temporaryCandidateOwner;

        public bool IsCandidateVisible => isCandidateVisible;
        public Vector3 LastObservedPosition => lastObservedPosition;
        public Transform Candidate => temporaryCandidate != null ? temporaryCandidate : candidate;
        public Transform VisionOrigin => visionOrigin;

        public bool TrySetTemporaryCandidate(Transform target, UnityEngine.Object owner)
        {
            if (target == null || owner == null) return false;
            if (temporaryCandidateOwner != null && temporaryCandidateOwner != owner) return false;
            temporaryCandidate = target;
            temporaryCandidateOwner = owner;
            return true;
        }

        public void ClearTemporaryCandidate(UnityEngine.Object owner)
        {
            if (owner == null || temporaryCandidateOwner != owner) return;
            temporaryCandidate = null;
            temporaryCandidateOwner = null;
        }

        private void Update()
        {
            RefreshVisibility();
        }

        public bool RefreshVisibility()
        {
            isCandidateVisible = TryGetVisibleCandidate(out lastObservedPosition);
            return isCandidateVisible;
        }

        public bool TryGetVisibleCandidate(out Vector3 observedPosition)
        {
            observedPosition = default;

            if (!TryEvaluateCandidate(Candidate, out var observation))
            {
                return false;
            }

            observedPosition = observation.ObservedPosition;
            return true;
        }

        public bool TryEvaluateCandidate(
            Transform targetCandidate,
            out StalkerPhysicalVisionObservation observation)
        {
            return TryEvaluateCandidate(targetCandidate, targetCandidate, out observation);
        }

        public bool TryEvaluateCandidate(
            Transform targetSample,
            Transform targetHierarchyRoot,
            out StalkerPhysicalVisionObservation observation)
            => EvaluateCandidate(targetSample, targetHierarchyRoot, 1f, out observation);

        public bool TryEvaluateV02Candidate(Transform targetSample, Transform targetHierarchyRoot, int tier,
            out StalkerPhysicalVisionObservation observation) => EvaluateCandidate(targetSample, targetHierarchyRoot,
                (float)EchoProtocol.AI.Common.AED.AEDV02PilotPolicy.Sensory(tier), out observation);

        private bool EvaluateCandidate(Transform targetSample, Transform targetHierarchyRoot, float rangeMultiplier,
            out StalkerPhysicalVisionObservation observation)
        {
            observation = default;

            if (visionOrigin == null
                || targetSample == null
                || targetHierarchyRoot == null
                || visionDistance <= 0f
                || visionAngle <= 0f)
            {
                return false;
            }

            if (EchoProtocol.AI.AED.AEDV02SafeRoomMarker.ContainsExpeditionStartRoom(targetHierarchyRoot.position)
                || (targetSample != targetHierarchyRoot && !targetSample.IsChildOf(targetHierarchyRoot)))
            {
                return false;
            }

            var originPosition = visionOrigin.position;
            var candidatePosition = targetSample.position;
            float range = visionDistance * rangeMultiplier;

            // Observation geometry must always describe the actual candidate sample.
            if (!TryGetVisibleDirection(
                    originPosition,
                    candidatePosition,
                    false,
                    out var observedDirection,
                    out var distance, range))
            {
                return false;
            }

            //
            // Player targets use the current CharacterController bounds so LOS
            // follows the real standing/crouching body volume.
            //
            // Generic targets keep the existing center/chest behaviour so the
            // sensor contract for non-player candidates remains unchanged.
            //
            var characterController =
                targetHierarchyRoot.GetComponent<CharacterController>();

            if (characterController != null
                && characterController.enabled
                && characterController.gameObject.activeInHierarchy)
            {
                if (!HasVisibleCharacterControllerSample(
                        targetHierarchyRoot,
                        characterController,
                        originPosition, range))
                {
                    return false;
                }
            }
            else
            {
                var chestPosition =
                    candidatePosition + Vector3.up * 1.0f;

                var chestVisible =
                    TryGetVisibleDirection(
                        originPosition,
                        chestPosition,
                        false,
                        out var chestDirection,
                        out var chestDistance, range)
                    && !HasLineOfSightBlocker(
                        targetHierarchyRoot,
                        originPosition,
                        chestDirection,
                        chestDistance);

                if (!chestVisible
                    && HasLineOfSightBlocker(
                        targetHierarchyRoot,
                        originPosition,
                        observedDirection,
                        distance))
                {
                    return false;
                }
            }

            observation = new StalkerPhysicalVisionObservation(
                targetSample,
                candidatePosition,
                observedDirection,
                distance);
            return true;
        }

        public bool CanSeePoint(Vector3 worldPoint)
        {
            if (visionOrigin == null || visionDistance <= 0f || visionAngle <= 0f)
            {
                return false;
            }

            var originPosition = visionOrigin.position;
            if (!TryGetVisibleDirection(originPosition, worldPoint, true, out var direction, out var distance))
            {
                return false;
            }

            return distance <= Mathf.Epsilon || !HasLineOfSightBlocker(null, originPosition, direction, distance);
        }

        public bool TryGetVisibleFlashlightClue(
            Transform beamTransform,
            Transform beamOwnerRoot,
            float beamRange,
            float beamSpotAngle,
            out Vector3 cluePosition)
        {
            cluePosition = default;
            if (beamTransform == null || beamOwnerRoot == null || beamRange <= 0f)
            {
                return false;
            }

            float sampleAngle = Mathf.Clamp(beamSpotAngle * 0.3f, 3f, 18f);
            Vector3 forward = beamTransform.forward.normalized;
            return TryGetVisibleFlashlightSurface(beamTransform.position, forward, beamOwnerRoot, beamRange, out cluePosition)
                || TryGetVisibleFlashlightSurface(beamTransform.position,
                    Quaternion.AngleAxis(-sampleAngle, beamTransform.up) * forward,
                    beamOwnerRoot, beamRange, out cluePosition)
                || TryGetVisibleFlashlightSurface(beamTransform.position,
                    Quaternion.AngleAxis(sampleAngle, beamTransform.up) * forward,
                    beamOwnerRoot, beamRange, out cluePosition)
                || TryGetVisibleFlashlightSurface(beamTransform.position,
                    Quaternion.AngleAxis(-sampleAngle, beamTransform.right) * forward,
                    beamOwnerRoot, beamRange, out cluePosition)
                || TryGetVisibleFlashlightSurface(beamTransform.position,
                    Quaternion.AngleAxis(sampleAngle, beamTransform.right) * forward,
                    beamOwnerRoot, beamRange, out cluePosition);
        }

        public bool IsIlluminatedByFlashlight(
            Transform beamTransform,
            Transform beamOwnerRoot,
            float beamRange,
            float beamSpotAngle)
        {
            if (beamTransform == null
                || beamOwnerRoot == null
                || beamRange <= 0f
                || beamSpotAngle <= 0f)
            {
                return false;
            }

            Vector3 targetPosition = visionOrigin != null
                ? visionOrigin.position
                : transform.position;
            Vector3 toStalker = targetPosition - beamTransform.position;
            float distance = toStalker.magnitude;

            if (distance <= Mathf.Epsilon || distance > beamRange)
            {
                return false;
            }

            Vector3 direction = toStalker / distance;
            if (Vector3.Angle(beamTransform.forward, direction) > beamSpotAngle * 0.5f)
            {
                return false;
            }

            return !HasLineOfSightBlocker(beamOwnerRoot, beamTransform.position, direction, distance);
        }

        private bool TryGetVisibleFlashlightSurface(
            Vector3 beamOrigin,
            Vector3 beamDirection,
            Transform beamOwnerRoot,
            float beamRange,
            out Vector3 cluePosition)
        {
            cluePosition = default;
            RaycastHit[] hits = Physics.RaycastAll(beamOrigin, beamDirection.normalized,
                beamRange, losBlockerMask, QueryTriggerInteraction.Ignore);
            if (hits.Length == 0)
            {
                return false;
            }

            Array.Sort(hits, CompareHitDistance);
            foreach (RaycastHit hit in hits)
            {
                if (ShouldIgnoreHit(hit.transform, beamOwnerRoot))
                {
                    continue;
                }

                Vector3 surfacePoint = hit.point + hit.normal * 0.03f;
                if (!CanSeePoint(surfacePoint))
                {
                    return false;
                }

                cluePosition = surfacePoint;
                return true;
            }

            return false;
        }

        public Vector3 GetObservationPointForGroundPoint(Vector3 groundPoint)
        {
            if (visionOrigin == null)
            {
                return groundPoint;
            }

            var eyeHeight = visionOrigin.position.y - transform.position.y;
            return groundPoint + Vector3.up * eyeHeight;
        }

        public int CollectVisibleCandidates(
            IReadOnlyList<Transform> candidates,
            List<StalkerPhysicalVisionObservation> results)
        {
            if (candidates == null)
            {
                throw new ArgumentNullException(nameof(candidates));
            }

            if (results == null)
            {
                throw new ArgumentNullException(nameof(results));
            }

            results.Clear();

            for (var i = 0; i < candidates.Count; i++)
            {
                var targetCandidate = candidates[i];
                if (targetCandidate == null)
                {
                    continue;
                }

                if (TryEvaluateCandidate(targetCandidate, out var observation))
                {
                    results.Add(observation);
                }
            }

            return results.Count;
        }

        private bool TryGetVisibleDirection(
            Vector3 originPosition,
            Vector3 targetPosition,
            bool allowOriginPoint,
            out Vector3 direction,
            out float distance, float range = -1f)
        {
            direction = default;
            distance = 0f;

            var toTarget = targetPosition - originPosition;
            var sqrDistance = toTarget.sqrMagnitude;
            float effectiveDistance = range > 0 ? range : visionDistance;
            var maxSqrDistance = effectiveDistance * effectiveDistance;

            if (sqrDistance > maxSqrDistance)
            {
                return false;
            }

            if (sqrDistance <= Mathf.Epsilon)
            {
                return allowOriginPoint;
            }

            var angleToTarget = Vector3.Angle(visionOrigin.forward, toTarget);
            if (angleToTarget > visionAngle * 0.5f)
            {
                return false;
            }

            distance = Mathf.Sqrt(sqrDistance);
            direction = toTarget.normalized;
            return true;
        }

        private bool HasVisibleCharacterControllerSample(
            Transform targetHierarchyRoot,
            CharacterController characterController,
            Vector3 originPosition, float range)
        {
            var bounds =
                characterController.bounds;

            if (bounds.size.sqrMagnitude <= Mathf.Epsilon)
            {
                return false;
            }

            var center =
                bounds.center;

            var verticalOffset =
                bounds.extents.y * 0.72f;

            var horizontalRadius =
                Mathf.Max(
                    0.05f,
                    Mathf.Min(
                        bounds.extents.x,
                        bounds.extents.z) * 0.70f);

            var horizontalToTarget =
                center - originPosition;

            horizontalToTarget.y = 0f;

            Vector3 right;

            if (horizontalToTarget.sqrMagnitude > Mathf.Epsilon)
            {
                right =
                    Vector3.Cross(
                        Vector3.up,
                        horizontalToTarget.normalized)
                    .normalized;
            }
            else
            {
                right =
                    targetHierarchyRoot.right;
            }

            //
            // Center / torso.
            //
            if (IsLineOfSightSampleVisible(
                    targetHierarchyRoot,
                    originPosition,
                    center, range))
            {
                return true;
            }

            //
            // Upper and lower body.
            //
            if (IsLineOfSightSampleVisible(
                    targetHierarchyRoot,
                    originPosition,
                    center + Vector3.up * verticalOffset, range))
            {
                return true;
            }

            if (IsLineOfSightSampleVisible(
                    targetHierarchyRoot,
                    originPosition,
                    center - Vector3.up * verticalOffset, range))
            {
                return true;
            }

            //
            // Left / right side of the torso.
            //
            if (IsLineOfSightSampleVisible(
                    targetHierarchyRoot,
                    originPosition,
                    center + right * horizontalRadius, range))
            {
                return true;
            }

            if (IsLineOfSightSampleVisible(
                    targetHierarchyRoot,
                    originPosition,
                    center - right * horizontalRadius, range))
            {
                return true;
            }

            //
            // Upper-left / upper-right body samples.
            // These are important for racks/shelves where only a shoulder
            // or upper torso is visible through a physical opening.
            //
            var upperBody =
                center + Vector3.up * (verticalOffset * 0.55f);

            if (IsLineOfSightSampleVisible(
                    targetHierarchyRoot,
                    originPosition,
                    upperBody + right * horizontalRadius, range))
            {
                return true;
            }

            return IsLineOfSightSampleVisible(
                targetHierarchyRoot,
                originPosition,
                upperBody - right * horizontalRadius, range);
        }

        private bool IsLineOfSightSampleVisible(
            Transform targetHierarchyRoot,
            Vector3 originPosition,
            Vector3 samplePosition, float range = -1f)
        {
            if (!TryGetVisibleDirection(
                    originPosition,
                    samplePosition,
                    false,
                    out var direction,
                    out var distance, range))
            {
                return false;
            }

            return !HasLineOfSightBlocker(
                targetHierarchyRoot,
                originPosition,
                direction,
                distance);
        }

        private bool HasLineOfSightBlocker(
            Transform targetHierarchyRoot,
            Vector3 originPosition,
            Vector3 direction,
            float distance)
        {
            var hits = Physics.RaycastAll(
                originPosition,
                direction,
                distance,
                losBlockerMask,
                QueryTriggerInteraction.Ignore);

            if (hits.Length == 0)
            {
                return false;
            }

            System.Array.Sort(hits, CompareHitDistance);

            for (var i = 0; i < hits.Length; i++)
            {
                var hitTransform = hits[i].transform;
                if (ShouldIgnoreHit(hitTransform, targetHierarchyRoot))
                {
                    continue;
                }

                return true;
            }

            return false;
        }

        private bool ShouldIgnoreHit(Transform hitTransform, Transform targetHierarchyRoot)
        {
            if (hitTransform == null)
            {
                return true;
            }

            if (targetHierarchyRoot != null
                && (hitTransform == targetHierarchyRoot || hitTransform.IsChildOf(targetHierarchyRoot)))
            {
                return true;
            }

            return hitTransform == transform || hitTransform.IsChildOf(transform);
        }

        private static int CompareHitDistance(RaycastHit left, RaycastHit right)
        {
            return left.distance.CompareTo(right.distance);
        }

        private void OnDrawGizmosSelected()
        {
            var origin = visionOrigin != null ? visionOrigin : transform;
            var visibleNow = TryGetVisibleCandidate(out var observedPosition);

            Gizmos.color = visibleNow ? Color.green : Color.yellow;
            Gizmos.DrawWireSphere(origin.position, visionDistance);

            var halfAngle = visionAngle * 0.5f;
            var leftDirection = Quaternion.AngleAxis(-halfAngle, Vector3.up) * origin.forward;
            var rightDirection = Quaternion.AngleAxis(halfAngle, Vector3.up) * origin.forward;

            Gizmos.DrawLine(origin.position, origin.position + leftDirection.normalized * visionDistance);
            Gizmos.DrawLine(origin.position, origin.position + rightDirection.normalized * visionDistance);

            if (Candidate == null)
            {
                return;
            }

            Gizmos.color = visibleNow ? Color.green : Color.red;
            Gizmos.DrawLine(origin.position, Candidate.position);

            if (visibleNow)
            {
                Gizmos.DrawWireSphere(observedPosition, 0.25f);
            }
        }
    }
}
