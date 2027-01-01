using System.Collections.Generic;
using UnityEngine;

namespace PoARtal.Cutouts.Tracking
{
    [DefaultExecutionOrder(-100)]
    [DisallowMultipleComponent]
    public sealed class ObjectTrackerRegistry : MonoBehaviour
    {
        [Header("Auto-Attach Settings")]
        [Tooltip("حداکثر فاصله مجاز بین کات‌اوت و ترکر هنگام اتصال خودکار (متر). مقدار 0 یعنی بدون محدودیت.")]
        [SerializeField] private float maxAutoAttachDistance = 1.5f;
        [SerializeField] private bool allowMultipleCutoutsPerTracker;

        private readonly List<IObjectPoseProvider> providers = new();
        private readonly List<TrackedCutout> activeCutouts = new();
        private readonly Dictionary<IObjectPoseProvider, TrackedCutout> assignments = new();

        public static ObjectTrackerRegistry Instance { get; private set; }
        public IReadOnlyList<IObjectPoseProvider> Providers => providers;
        public IReadOnlyList<TrackedCutout> ActiveCutouts => activeCutouts;

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Debug.LogWarning("[Tracking] Duplicate ObjectTrackerRegistry detected.", this);
                return;
            }
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
                Instance = null;
        }

        public void RegisterProvider(IObjectPoseProvider provider)
        {
            if (provider != null && !providers.Contains(provider))
                providers.Add(provider);
        }

        public void UnregisterProvider(IObjectPoseProvider provider)
        {
            if (provider == null) return;
            providers.Remove(provider);
        }

        public void RegisterCutout(TrackedCutout cutout)
        {
            if (cutout != null && !activeCutouts.Contains(cutout))
                activeCutouts.Add(cutout);
        }

        public void UnregisterCutout(TrackedCutout cutout)
        {
            if (cutout != null)
                activeCutouts.Remove(cutout);
        }

        public void SetAssignment(TrackedCutout cutout, IObjectPoseProvider newProvider)
        {
            ReleaseAllForCutout(cutout);
            if (!allowMultipleCutoutsPerTracker && newProvider != null && cutout != null)
                assignments[newProvider] = cutout;
        }

        public void ReleaseAssignment(TrackedCutout cutout, IObjectPoseProvider provider)
        {
            if (provider == null) return;
            if (assignments.TryGetValue(provider, out var owner) && owner == cutout)
                assignments.Remove(provider);
        }

        private void ReleaseAllForCutout(TrackedCutout cutout)
        {
            IObjectPoseProvider staleKey = null;
            foreach (var pair in assignments)
            {
                if (pair.Value == cutout)
                {
                    staleKey = pair.Key;
                    break;
                }
            }
            if (staleKey != null)
                assignments.Remove(staleKey);
        }

        private bool IsAssignedToOther(IObjectPoseProvider provider, TrackedCutout requester)
        {
            return assignments.TryGetValue(provider, out var owner) && owner != null && owner != requester;
        }

        public bool AttachNearest(TrackedCutout cutout)
        {
            if (cutout == null) return false;

            float bestSqrDistance = maxAutoAttachDistance > 0f
                ? maxAutoAttachDistance * maxAutoAttachDistance
                : float.PositiveInfinity;

            IObjectPoseProvider bestProvider = null;
            Vector3 cutoutPos = cutout.transform.position;

            foreach (var provider in providers)
            {
                if (provider == null || !provider.IsTracking) continue;
                if (!allowMultipleCutoutsPerTracker && IsAssignedToOther(provider, cutout)) continue;
                if (!provider.TryGetWorldPose(out Vector3 pos, out _)) continue;

                float sqrDist = (pos - cutoutPos).sqrMagnitude;
                if (sqrDist <= bestSqrDistance)
                {
                    bestSqrDistance = sqrDist;
                    bestProvider = provider;
                }
            }

            if (bestProvider == null)
            {
                Debug.LogWarning("[Tracking] No available active tracker found near the new cutout. Cutout will stay frozen until a tracker is attached.", cutout);
                return false;
            }

            return cutout.Attach(bestProvider);
        }
    }
}
