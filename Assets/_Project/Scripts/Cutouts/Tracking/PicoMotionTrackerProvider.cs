using UnityEngine;

namespace PoARtal.Cutouts.Tracking
{
    public enum MotionTrackerConfidenceState
    {
        Invalid = 0,
        StaticAccurate = 1,
        ThreeDoFAccurate = 2,
        SixDoFAccurate = 3
    }

    /// <summary>
    /// Represents a single physical PICO Motion Tracker as an IObjectPoseProvider.
    /// Kept alive across temporary disconnects so attached TrackedCutout components
    /// preserve their offset and resume tracking automatically when the tracker returns.
    /// </summary>
    public sealed class PicoMotionTrackerProvider : IObjectPoseProvider
    {
        private Vector3 worldPosition;
        private Quaternion worldRotation = Quaternion.identity;
        private bool sampleValid;
        private float lastValidTime = float.NegativeInfinity;
        private bool requireAccurate6DoF;
        private bool allowStaticAccurate;
        private float maxSampleAgeSeconds;

        public string SerialNumber { get; }
        public string SourceId { get; }
        public bool IsConnected { get; private set; }
        public MotionTrackerConfidenceState Confidence { get; private set; }
        public float LastValidTime => lastValidTime;

        public bool IsTracking
        {
            get
            {
                if (!IsConnected || !sampleValid)
                    return false;

                if (!IsConfidenceAcceptable(Confidence))
                    return false;

                if (maxSampleAgeSeconds > 0f && (Time.unscaledTime - lastValidTime) > maxSampleAgeSeconds)
                    return false;

                return true;
            }
        }

        public PicoMotionTrackerProvider(
            string serialNumber,
            bool requireAccurate6DoF,
            bool allowStaticAccurate,
            float maxSampleAgeSeconds)
        {
            SerialNumber = serialNumber;
            SourceId = $"PICO_MT_{serialNumber}";
            ApplySettings(requireAccurate6DoF, allowStaticAccurate, maxSampleAgeSeconds);
        }

        internal void ApplySettings(
            bool requireAccurate6DoF,
            bool allowStaticAccurate,
            float maxSampleAgeSeconds)
        {
            this.requireAccurate6DoF = requireAccurate6DoF;
            this.allowStaticAccurate = allowStaticAccurate;
            this.maxSampleAgeSeconds = maxSampleAgeSeconds;
        }

        internal void MarkConnected(bool connected)
        {
            IsConnected = connected;
            if (!connected)
            {
                sampleValid = false;
                Confidence = MotionTrackerConfidenceState.Invalid;
            }
        }

        internal void UpdateWorldPose(
            Vector3 position,
            Quaternion rotation,
            MotionTrackerConfidenceState confidence,
            bool poseValid)
        {
            Confidence = confidence;

            if (!poseValid || !IsConfidenceAcceptable(confidence) || !IsFinite(position) || !IsFinite(rotation))
            {
                sampleValid = false;
                return;
            }

            float rotNormSq = rotation.x * rotation.x + rotation.y * rotation.y +
                              rotation.z * rotation.z + rotation.w * rotation.w;
            if (rotNormSq < 0.0001f)
            {
                sampleValid = false;
                return;
            }

            worldPosition = position;
            worldRotation = rotation.normalized;
            sampleValid = true;
            lastValidTime = Time.unscaledTime;
        }

        internal void MarkSampleLost()
        {
            sampleValid = false;
            Confidence = MotionTrackerConfidenceState.Invalid;
        }

        public bool TryGetWorldPose(out Vector3 position, out Quaternion rotation)
        {
            if (!IsTracking)
            {
                position = Vector3.zero;
                rotation = Quaternion.identity;
                return false;
            }

            position = worldPosition;
            rotation = worldRotation;
            return true;
        }

        private bool IsConfidenceAcceptable(MotionTrackerConfidenceState state)
        {
            if (!requireAccurate6DoF)
                return state != MotionTrackerConfidenceState.Invalid;

            if (state == MotionTrackerConfidenceState.SixDoFAccurate)
                return true;

            return allowStaticAccurate && state == MotionTrackerConfidenceState.StaticAccurate;
        }

        private static bool IsFinite(Vector3 v) =>
            !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) &&
            !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);

        private static bool IsFinite(Quaternion q) =>
            !float.IsNaN(q.x) && !float.IsNaN(q.y) && !float.IsNaN(q.z) && !float.IsNaN(q.w) &&
            !float.IsInfinity(q.x) && !float.IsInfinity(q.y) && !float.IsInfinity(q.z) && !float.IsInfinity(q.w);
    }
}
