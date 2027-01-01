using UnityEngine;

namespace PoARtal.Cutouts.Tracking
{
    public interface IObjectPoseProvider
    {
        string SourceId { get; }
        bool IsTracking { get; }
        bool TryGetWorldPose(out Vector3 position, out Quaternion rotation);
    }
}
