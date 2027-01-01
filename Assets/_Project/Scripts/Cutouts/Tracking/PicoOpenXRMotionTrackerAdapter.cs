using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace PoARtal.Cutouts.Tracking
{
    [DisallowMultipleComponent]
    public sealed class PicoOpenXRMotionTrackerAdapter : MonoBehaviour, IPicoMotionTrackerAdapter
    {
        [Header("Tracker Request Settings")]
        [Tooltip("تعداد دقیق موشن‌ترکرهایی که به هدست وصل کرده‌اید (مثلاً 1 یا 2). اگر با تعداد متصل فرق کند، هدست پنل کالیبراسیون را باز می‌کند.")]
        [SerializeField, Range(0, 3)] private int expectedTrackerCount = 1;
        [Tooltip("حداقل فاصله زمانی بین دو درخواست مجدد هنگام خطای Mode Mismatch (ثانیه).")]
        [SerializeField, Min(2f)] private float reRequestCooldownSeconds = 6f;

        [Header("Diagnostics")]
        [SerializeField] private bool logLocationFlagChanges = true;

        private readonly List<long> idBuffer = new();
        private readonly Dictionary<long, ulong> lastLoggedFlags = new();

        private bool requestSent;
        private float nextAllowedRequestTime = float.NegativeInfinity;

        public bool IsReady => PoARtalMotionTrackingFeature.IsReady;

        public bool Initialize(out string statusMessage)
        {
            requestSent = false;
            nextAllowedRequestTime = float.NegativeInfinity;
            lastLoggedFlags.Clear();

            if (!PoARtalMotionTrackingFeature.ExtensionEnabled)
            {
                statusMessage = "XR_PICO_motion_tracking not enabled (enable PoARtal Motion Tracking in OpenXR settings).";
                return false;
            }

            if (!PoARtalMotionTrackingFeature.FunctionsResolved)
            {
                statusMessage = "Failed to resolve XR_PICO_motion_tracking functions.";
                return false;
            }

            statusMessage = IsReady ? "OpenXR Motion Tracking ready" : "Waiting for OpenXR session";
            return true;
        }

        public bool EnsureObjectTrackingMode(out string statusMessage)
        {
            PoARtalMotionTrackingFeature.FlushLogs();

            if (!IsReady)
            {
                statusMessage = "Waiting for OpenXR session";
                return false;
            }

            if (!requestSent && Time.unscaledTime >= nextAllowedRequestTime)
            {
                nextAllowedRequestTime = Time.unscaledTime + reRequestCooldownSeconds;
                int res = PoARtalMotionTrackingFeature.RequestTrackers((uint)Mathf.Clamp(expectedTrackerCount, 0, 3));
                if (res != 0)
                {
                    statusMessage = $"xrRequestMotionTrackerDevicePICO failed (XrResult={res})";
                    return false;
                }
                requestSent = true;
            }

            statusMessage = PoARtalMotionTrackingFeature.HasCompletedRequest
                ? "Object Tracking active"
                : $"Requested {expectedTrackerCount} tracker(s), waiting for runtime event...";
            return true;
        }

        public bool GetConnectedSerialNumbers(List<string> results)
        {
            PoARtalMotionTrackingFeature.FlushLogs();
            results.Clear();

            if (!IsReady)
                return false;

            PoARtalMotionTrackingFeature.CopyConnectedTrackerIds(idBuffer);
            for (int i = 0; i < idBuffer.Count; i++)
                results.Add(idBuffer[i].ToString(CultureInfo.InvariantCulture));

            return true;
        }

        public bool TryGetTrackerPose(
            string serialNumber,
            out Vector3 position,
            out Quaternion rotation,
            out MotionTrackerConfidenceState confidence,
            out bool isGlobalSpace)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            confidence = MotionTrackerConfidenceState.Invalid;
            isGlobalSpace = false;

            if (!IsReady || !long.TryParse(serialNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out long trackerId))
                return false;

            int res = PoARtalMotionTrackingFeature.TryLocateTracker(
                trackerId, out position, out rotation, out confidence, out ulong flags);

            if (res == PoARtalMotionTrackingFeature.XR_ERROR_MOTION_TRACKING_MODE_MISMATCH_PICO)
            {
                if (Time.unscaledTime >= nextAllowedRequestTime)
                {
                    Debug.LogWarning("[PoARtalMT] Mode mismatch detected; re-requesting Object Tracking mode.", this);
                    requestSent = false;
                    EnsureObjectTrackingMode(out _);
                }
                return false;
            }

            if (res != 0)
                return false;

            if (logLocationFlagChanges)
            {
                if (!lastLoggedFlags.TryGetValue(trackerId, out ulong prev) || prev != flags)
                {
                    lastLoggedFlags[trackerId] = flags;
                    Debug.Log($"[PoARtalMT] Tracker {trackerId} flags=0x{flags:X} -> {confidence}, localPos={position:F3}");
                }
            }

            return confidence != MotionTrackerConfidenceState.Invalid;
        }

        public void Shutdown()
        {
            requestSent = false;
            lastLoggedFlags.Clear();
        }
    }
}
