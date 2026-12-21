using UnityEngine;
using UnityEngine.Events;

namespace PoARtal.Cutouts
{
    // Reuse the team's visual content only. The original controller owns 2D selections.
    public sealed class VolumeEditMenu
    {
        readonly RectTransform root;
        readonly VRMenuButton resize, delete;
        public Transform Target { get; private set; }

        public VolumeEditMenu(Transform parent, GameObject content, UnityAction onResize, UnityAction onDelete)
        {
            root = (RectTransform)new GameObject("3D Cutout Menu", typeof(RectTransform)).transform;
            root.SetParent(parent, false);
            root.gameObject.SetActive(false);
            root.gameObject.layer = content.layer;
            var canvas = root.gameObject.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            root.sizeDelta = ((RectTransform)content.transform).sizeDelta;
            root.localScale = Vector3.one * .001f;
            var bar = Object.Instantiate(content, root, false);
            bar.SetActive(true);
            resize = Bind(bar, "ResizeButton", onResize);
            delete = Bind(bar, "DeleteButton", onDelete);
        }

        static VRMenuButton Bind(GameObject bar, string name, UnityAction action)
        {
            var button = bar.transform.Find(name).GetComponent<VRMenuButton>();
            button.onClick = new UnityEvent();
            button.onClick.AddListener(action);
            return button;
        }

        public void Close()
        {
            Target = null;
            root.gameObject.SetActive(false);
        }

        public void Select(Transform target, Transform eye)
        {
            if (!target || target == Target || !eye) { Close(); return; }
            Target = target;
            root.gameObject.SetActive(true);
            Place(eye);
            Canvas.ForceUpdateCanvases();
            resize.FitColliderToRect();
            delete.FitColliderToRect();
        }

        public void Place(Transform eye)
        {
            if (!Target || !Target.gameObject.activeInHierarchy || !eye) { Close(); return; }
            var forward = Target.position - eye.position;
            if (forward.sqrMagnitude < .0001f) forward = eye.forward;
            var facing = Quaternion.LookRotation(forward, eye.up);
            var right = facing * Vector3.right;
            // Project the oriented half-extents onto the viewer's horizontal axis.
            var m = Target.localToWorldMatrix;
            float radius = 0;
            for (int i = 0; i < 3; i++)
                radius += .5f * Mathf.Abs(Vector3.Dot(right, m.GetColumn(i)));
            float offset = radius + .035f + root.rect.width * root.lossyScale.x * .5f;
            root.SetPositionAndRotation(Target.position + right * offset - forward.normalized * .035f, facing);
        }
    }
}
