using System.Collections.Generic;
using UnityEngine;

namespace PoARtal.Cutouts.Tracking
{
    [DisallowMultipleComponent]
    public sealed class TrackedCutout : MonoBehaviour
    {
        [Header("Tracking Settings")]
        [SerializeField] private bool trackingEnabled = true;
        [SerializeField, Range(0f, 1f)] private float recoveryBlendSeconds = 0.2f;

        private readonly HashSet<string> pauseReasons = new();
        private Vector3 localPositionOffset;
        private Quaternion localRotationOffset = Quaternion.identity;
        private bool hasOffset;

        private bool wasTracking;
        private float recoverElapsed;
        private Vector3 recoverStartPos;
        private Quaternion recoverStartRot = Quaternion.identity;

        public IObjectPoseProvider Provider { get; private set; }
        public bool HasProvider => Provider != null;
        public bool TrackingEnabled => trackingEnabled;
        public bool IsPaused => pauseReasons.Count > 0;
        public bool IsActivelyTracking { get; private set; }
        public bool IsFrozen => trackingEnabled && !IsPaused && !IsActivelyTracking;
        public Vector3 LastTrackedPosition { get; private set; }

        private void OnEnable()
        {
            LastTrackedPosition = transform.position;
            ObjectTrackerRegistry.Instance?.RegisterCutout(this);
        }

        private void OnDisable()
        {
            IsActivelyTracking = false;
            ObjectTrackerRegistry.Instance?.UnregisterCutout(this);
        }

        private void OnDestroy()
        {
            Detach();
        }

        public bool Attach(IObjectPoseProvider provider)
        {
            if (provider == null) return false;
            if (!provider.TryGetWorldPose(out Vector3 trackerPos, out Quaternion trackerRot))
                return false;

            if (Provider != null && Provider != provider)
                ObjectTrackerRegistry.Instance?.ReleaseAssignment(this, Provider);

            Provider = provider;
            ObjectTrackerRegistry.Instance?.SetAssignment(this, provider);

            StoreOffsetFromPose(trackerPos, trackerRot);
            wasTracking = true;
            recoverElapsed = recoveryBlendSeconds;
            IsActivelyTracking = trackingEnabled && !IsPaused;
            LastTrackedPosition = transform.position;

            Debug.Log($"[Tracking] '{name}' attached to '{provider.SourceId}'.", this);
            return true;
        }

        public void Detach()
        {
            if (Provider != null)
                ObjectTrackerRegistry.Instance?.ReleaseAssignment(this, Provider);

            Provider = null;
            hasOffset = false;
            wasTracking = false;
            IsActivelyTracking = false;
        }

        public void SetTrackingEnabled(bool enabled)
        {
            if (trackingEnabled == enabled) return;
            trackingEnabled = enabled;
            if (enabled)
            {
                wasTracking = false;
                recoverElapsed = 0f;
            }
            else
            {
                IsActivelyTracking = false;
            }
        }

        public void Pause(string reason)
        {
            pauseReasons.Add(reason);
            IsActivelyTracking = false;
        }

        public void Resume(string reason)
        {
            pauseReasons.Remove(reason);
        }

        public bool RecalibrateOffset()
        {
            if (Provider == null || !Provider.IsTracking ||
                !Provider.TryGetWorldPose(out Vector3 trackerPos, out Quaternion trackerRot))
            {
                Debug.LogWarning($"[Tracking] Cannot recalibrate '{name}': tracker is not currently tracking. Keeping previous offset.", this);
                return false;
            }

            StoreOffsetFromPose(trackerPos, trackerRot);
            wasTracking = true;
            recoverElapsed = recoveryBlendSeconds;
            LastTrackedPosition = transform.position;
            return true;
        }

        private void StoreOffsetFromPose(Vector3 trackerPos, Quaternion trackerRot)
        {
            Quaternion invTrackerRot = Quaternion.Inverse(trackerRot);
            localPositionOffset = invTrackerRot * (transform.position - trackerPos);
            localRotationOffset = invTrackerRot * transform.rotation;
            hasOffset = true;
        }

        private void Update()
        {
            if (!trackingEnabled || IsPaused || Provider == null || !hasOffset)
            {
                IsActivelyTracking = false;
                return;
            }

            if (!Provider.IsTracking ||
                !Provider.TryGetWorldPose(out Vector3 trackerPos, out Quaternion trackerRot))
            {
                // Keep cutout frozen at its last valid world pose.
                IsActivelyTracking = false;
                wasTracking = false;
                return;
            }

            Vector3 targetPos = trackerPos + trackerRot * localPositionOffset;
            Quaternion targetRot = trackerRot * localRotationOffset;

            if (!wasTracking)
            {
                wasTracking = true;
                recoverElapsed = 0f;
                recoverStartPos = transform.position;
                recoverStartRot = transform.rotation;
            }

            if (recoveryBlendSeconds > 0f && recoverElapsed < recoveryBlendSeconds)
            {
                recoverElapsed += Time.deltaTime;
                float t = Mathf.Clamp01(recoverElapsed / recoveryBlendSeconds);
                float smooth = t * t * (3f - 2f * t);
                transform.SetPositionAndRotation(
                    Vector3.Lerp(recoverStartPos, targetPos, smooth),
                    Quaternion.Slerp(recoverStartRot, targetRot, smooth)
                );
            }
            else
            {
                transform.SetPositionAndRotation(targetPos, targetRot);
            }

            LastTrackedPosition = transform.position;
            IsActivelyTracking = true;
        }
    }
}
