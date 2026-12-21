using UnityEngine;

namespace PoARtal.Cutouts
{
    // One active draft. Confirmed cutouts have no per-frame input or update code.
    public sealed class VolumeCutoutTool
    {
        readonly VolumePreview preview;
        Transform editing;
        public Transform Selected { get; private set; }
        public bool Editing => editing != null;
        int face = -1;

        public Transform PickVolume(Transform container, Ray ray)
        {
            if (Active) return null;
            Transform nearest = null;
            float best = 12f;
            var bounds = new Bounds(Vector3.zero, Vector3.one);
            foreach (Transform item in container)
            {
                if (!item.gameObject.activeSelf) continue;
                var local = new Ray(item.InverseTransformPoint(ray.origin), item.InverseTransformVector(ray.direction));
                if (!bounds.IntersectRay(local, out float distance)) continue;
                float world = Vector3.Distance(item.TransformPoint(local.GetPoint(distance)), ray.origin);
                if (world >= best) continue;
                best = world;
                nearest = item;
            }
            return nearest;
        }

        public bool Edit(Transform container, Ray ray) => BeginEdit(PickVolume(container, ray));

        public bool BeginEdit(Transform target)
        {
            if (Active || !target || !target.gameObject.activeSelf) return false;
            editing = target;
            Selected = editing;
            preview.Root.SetPositionAndRotation(editing.position, editing.rotation);
            preview.SetSize(editing.localScale);
            editing.gameObject.SetActive(false);
            preview.Root.gameObject.SetActive(true);
            Release();
            return true;
        }

        public void DeleteEditing()
        {
            if (!editing) return;
            var removed = editing.gameObject;
            editing = Selected = null;
            Cancel();
            if (Application.isPlaying) Object.Destroy(removed);
            else Object.DestroyImmediate(removed);
        }
        bool grabbed;
        Vector3 startHand, startCenter, startSize;
        Quaternion startRotation, startGrip;
        float stickOffset;

        public VolumeCutoutTool(VolumePreview preview) => this.preview = preview;
        public bool Active => preview.Root.gameObject.activeSelf;

        public void Begin(Ray ray)
        {
            var forward = Vector3.ProjectOnPlane(ray.direction, Vector3.up);
            var rotation = forward.sqrMagnitude > 0.001f ? Quaternion.LookRotation(forward) : Quaternion.identity;
            preview.Root.SetPositionAndRotation(ray.GetPoint(0.55f), rotation);
            preview.SetSize(new Vector3(0.18f, 0.32f, 0.18f));
            preview.Root.gameObject.SetActive(true);
            Release();
        }

        public void Release()
        {
            face = -1;
            grabbed = false;
            preview.Highlight(-1);
        }

        public void Cancel()
        {
            Release();
            preview.Root.gameObject.SetActive(false);
            if (editing) editing.gameObject.SetActive(true);
            editing = null;
        }

        public void Confirm(Transform container, Material underlay)
        {
            if (!Active) return;
            var mask = editing ? editing.GetComponent<MeshRenderer>() :
                VolumePreview.CreatePart(container, "3D Cutout " + (container.childCount + 1), underlay);
            Selected = mask.transform;
            mask.transform.SetPositionAndRotation(preview.Root.position, preview.Root.rotation);
            mask.transform.localScale = preview.Size;
            Cancel();
        }

        public void Manipulate(Ray ray, Quaternion handRotation, bool grip, bool trigger,
            bool pressed, float stick, float dt)
        {
            float step = Mathf.Sign(stick) * Mathf.InverseLerp(0.18f, 1f, Mathf.Abs(stick)) * 0.45f * dt;
            var root = preview.Root;
            if (grip)
            {
                if (!grabbed)
                {
                    Release();
                    grabbed = true;
                    startHand = ray.origin;
                    startCenter = root.position;
                    startRotation = root.rotation;
                    startGrip = handRotation;
                }
                // Rotate around the box center, without orbiting around the hand.
                startCenter += ray.direction * step;
                root.SetPositionAndRotation(startCenter + ray.origin - startHand,
                    handRotation * Quaternion.Inverse(startGrip) * startRotation);
                return;
            }
            grabbed = false;
            if (!trigger) face = -1;
            if (face < 0)
            {
                int hover = preview.Pick(ray);
                preview.Highlight(hover);
                if (!pressed || hover < 0)
                {
                    root.position += ray.direction * step;
                    return;
                }
                face = hover;
                startHand = ray.origin;
                startCenter = root.position;
                startSize = preview.Size;
                stickOffset = 0f;
            }
            stickOffset += step;
            var normal = root.rotation * VolumePreview.LocalNormal(face);
            preview.Resize(face, startSize, startCenter, Vector3.Dot(ray.origin - startHand, normal) + stickOffset);
        }
    }
}
