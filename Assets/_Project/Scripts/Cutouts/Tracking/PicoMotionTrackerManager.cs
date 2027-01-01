using System.Collections.Generic;
using UnityEngine;

namespace PoARtal.Cutouts.Tracking
{
    /// <summary>
    /// Thin SDK bridge implemented per PICO Unity SDK / OpenXR version.
    /// Keeping it separate isolates SDK signature differences from the cutout tracking system.
    /// </summary>
    public interface IPicoMotionTrackerAdapter
    {
        bool IsReady { get; }
        bool Initialize(out string statusMessage);
        bool EnsureObjectTrackingMode(out string statusMessage);
        bool GetConnectedSerialNumbers(List<string> results);
        bool TryGetTrackerPose(
            string serialNumber,
            out Vector3 position,
            out Quaternion rotation,
            out MotionTrackerConfidenceState confidence,
            out bool isGlobalSpace);
        void Shutdown();
    }

    [DefaultExecutionOrder(-90)]
    [DisallowMultipleComponent]
    public sealed class PicoMotionTrackerManager : MonoBehaviour
    {
        [Header("References")]
        [Tooltip("معمولاً باید به XR Origin (VR) یا Camera Offset وصل شود (بسته به فضای خروجی SDK).")]
        [SerializeField] private Transform trackingOrigin;
        [Tooltip("اختیاری: اگر خالی بماند، به‌صورت خودکار روی همین GameObject جستجو می‌شود.")]
        [SerializeField] private MonoBehaviour adapterComponent;

        [Header("Polling & Filtering")]
        [SerializeField, Min(0.2f)] private float reconnectPollInterval = 1.0f;
        [SerializeField] private bool requireAccurate6DoF = true;
        [Tooltip("در حالت ایستای شیء روی میز، اگر SDK وضعیت Static Accurate برگرداند، همچنان معتبر محسوب شود.")]
        [SerializeField] private bool allowStaticAccurate = true;
        [SerializeField, Min(0.05f)] private float maxSampleAgeSeconds = 0.25f;
        [SerializeField] private bool logTrackerEvents = true;

        [Header("Runtime Status (Read Only)")]
        [SerializeField] private string sdkStatus = "Waiting for SDK adapter";
        [SerializeField] private int connectedCount;
        [SerializeField] private int trackingCount;

        private readonly Dictionary<string, PicoMotionTrackerProvider> providersBySerial = new();
        private readonly List<string> serialBuffer = new();
        private readonly HashSet<string> connectedThisPoll = new();

        private IPicoMotionTrackerAdapter adapter;
        private float nextPollTime = float.NegativeInfinity;
        private bool modeVerified;
        private bool registrySynced;

        public string SdkStatus => sdkStatus;
        public int ConnectedCount => connectedCount;
        public int TrackingCount => trackingCount;

        private void Awake()
        {
            ResolveAdapter();
        }

        private void OnEnable()
        {
            ResolveAdapter();
            nextPollTime = float.NegativeInfinity;
            modeVerified = false;
            registrySynced = false;

            if (adapter != null)
            {
                bool ok = adapter.Initialize(out string msg);
                sdkStatus = string.IsNullOrEmpty(msg) ? (ok ? "Initialized" : "Initialization failed") : msg;
                if (ok)
                    modeVerified = adapter.EnsureObjectTrackingMode(out sdkStatus);
            }
            else
            {
                sdkStatus = "No IPicoMotionTrackerAdapter attached yet";
            }

            RegisterKnownProviders();
        }

        private void OnDisable()
        {
            foreach (var provider in providersBySerial.Values)
            {
                provider.MarkConnected(false);
                ObjectTrackerRegistry.Instance?.UnregisterProvider(provider);
            }

            registrySynced = false;
            connectedCount = 0;
            trackingCount = 0;
            adapter?.Shutdown();
        }

        private void ResolveAdapter()
        {
            if (adapterComponent != null)
            {
                adapter = adapterComponent as IPicoMotionTrackerAdapter;
                if (adapter == null)
                    Debug.LogError("[Tracking] Assigned adapterComponent does not implement IPicoMotionTrackerAdapter.", this);
                return;
            }

            if (TryGetComponent<IPicoMotionTrackerAdapter>(out var found))
                adapter = found;
        }

        private void Update()
        {
            if (!registrySynced && ObjectTrackerRegistry.Instance != null)
                RegisterKnownProviders();

            if (adapter == null || !adapter.IsReady)
            {
                MarkAllSamplesLost();
                trackingCount = 0;
                return;
            }

            float now = Time.unscaledTime;
            if (now >= nextPollTime)
            {
                nextPollTime = now + reconnectPollInterval;

                if (!modeVerified)
                    modeVerified = adapter.EnsureObjectTrackingMode(out sdkStatus);

                if (modeVerified)
                    RefreshConnectedTrackers();
            }

            if (!modeVerified)
            {
                MarkAllSamplesLost();
                trackingCount = 0;
                return;
            }

            int activeTracking = 0;
            foreach (var pair in providersBySerial)
            {
                var provider = pair.Value;
                provider.ApplySettings(requireAccurate6DoF, allowStaticAccurate, maxSampleAgeSeconds);

                if (!provider.IsConnected)
                    continue;

                bool hasSample = adapter.TryGetTrackerPose(
                    provider.SerialNumber,
                    out Vector3 posePos,
                    out Quaternion poseRot,
                    out MotionTrackerConfidenceState confidence,
                    out bool isGlobalSpace);

                if (!hasSample)
                {
                    provider.MarkSampleLost();
                    continue;
                }

                Vector3 worldPos = posePos;
                Quaternion worldRot = poseRot;

                if (!isGlobalSpace && trackingOrigin != null)
                {
                    worldPos = trackingOrigin.TransformPoint(posePos);
                    worldRot = trackingOrigin.rotation * poseRot;
                }

                provider.UpdateWorldPose(worldPos, worldRot, confidence, true);
                if (provider.IsTracking)
                    activeTracking++;
            }

            trackingCount = activeTracking;
        }

        private void RefreshConnectedTrackers()
        {
            serialBuffer.Clear();
            connectedThisPoll.Clear();

            if (!adapter.GetConnectedSerialNumbers(serialBuffer))
            {
                foreach (var provider in providersBySerial.Values)
                    provider.MarkConnected(false);
                connectedCount = 0;
                return;
            }

            var registry = ObjectTrackerRegistry.Instance;
            foreach (string rawSerial in serialBuffer)
            {
                if (string.IsNullOrWhiteSpace(rawSerial))
                    continue;

                string serial = rawSerial.Trim();
                connectedThisPoll.Add(serial);

                if (!providersBySerial.TryGetValue(serial, out var provider))
                {
                    provider = new PicoMotionTrackerProvider(
                        serial,
                        requireAccurate6DoF,
                        allowStaticAccurate,
                        maxSampleAgeSeconds);
                    providersBySerial[serial] = provider;
                    if (logTrackerEvents)
                        Debug.Log($"[Tracking] Discovered PICO Motion Tracker '{provider.SourceId}'.", this);
                }

                if (!provider.IsConnected)
                {
                    provider.MarkConnected(true);
                    if (logTrackerEvents)
                        Debug.Log($"[Tracking] Tracker connected: '{provider.SourceId}'.", this);
                }

                registry?.RegisterProvider(provider);
            }

            int connected = 0;
            foreach (var pair in providersBySerial)
            {
                var provider = pair.Value;
                if (connectedThisPoll.Contains(provider.SerialNumber))
                {
                    connected++;
                }
                else if (provider.IsConnected)
                {
                    provider.MarkConnected(false);
                    if (logTrackerEvents)
                        Debug.LogWarning($"[Tracking] Tracker disconnected (cutout frozen): '{provider.SourceId}'.", this);
                }
            }

            connectedCount = connected;
        }

        private void RegisterKnownProviders()
        {
            var registry = ObjectTrackerRegistry.Instance;
            if (registry == null) return;

            foreach (var provider in providersBySerial.Values)
                registry.RegisterProvider(provider);

            registrySynced = true;
        }

        private void MarkAllSamplesLost()
        {
            foreach (var provider in providersBySerial.Values)
                provider.MarkSampleLost();
        }
    }
}
