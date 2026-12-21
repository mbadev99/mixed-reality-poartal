using UnityEngine;

namespace PoARtal.Cutouts
{
    // Only the placement differs for volumes. CutoutEditMenu owns the UI and both actions.
    public static class VolumeEditMenu
    {
        public static void Place(RectTransform root, Transform target, Transform eye, float gap, float depth)
        {
            if (!eye) return;
            var forward = target.position - eye.position;
            if (forward.sqrMagnitude < .0001f) forward = eye.forward;
            var facing = Quaternion.LookRotation(forward, eye.up);
            var right = facing * Vector3.right;
            // Project the oriented half-extents onto the viewer's horizontal axis.
            var m = target.localToWorldMatrix;
            float radius = 0;
            for (int i = 0; i < 3; i++)
                radius += .5f * Mathf.Abs(Vector3.Dot(right, m.GetColumn(i)));
            float offset = radius + gap + root.rect.width * root.lossyScale.x * .5f;
            root.SetPositionAndRotation(target.position + right * offset - forward.normalized * depth, facing);
        }
    }
}
