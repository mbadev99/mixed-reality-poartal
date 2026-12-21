using UnityEngine;
using UnityEngine.Rendering;

namespace PoARtal.Cutouts
{
    // Geometry is local to an unscaled pose. No handles participate in physics.
    public sealed class VolumePreview
    {
        public readonly Transform Root;
        public Vector3 Size { get; private set; }
        readonly Transform[] edges = new Transform[12];
        readonly MeshRenderer[] handles = new MeshRenderer[6];
        readonly Material red, yellow, green;
        int highlighted = -1;

        public static MeshRenderer CreatePart(Transform parent, string name, Material material)
        {
            var part = GameObject.CreatePrimitive(PrimitiveType.Cube);
            part.name = name;
            part.transform.SetParent(parent, false);
            var collider = part.GetComponent<BoxCollider>();
            collider.enabled = false;
            if (Application.isPlaying) Object.Destroy(collider);
            else Object.DestroyImmediate(collider);
            var renderer = part.GetComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.sharedMaterial = material;
            return renderer;
        }

        public VolumePreview(Transform parent, Shader shader)
        {
            Root = new GameObject("Volume Preview").transform;
            Root.SetParent(parent, false);
            Root.gameObject.SetActive(false);
            red = new Material(shader) { color = new Color(1f, 0.015f, 0.015f) };
            yellow = new Material(shader) { color = new Color(1f, 0.7f, 0.02f), renderQueue = 4001 };
            green = new Material(shader) { color = new Color(0.05f, 1f, 0.25f), renderQueue = 4002 };
            for (int i = 0; i < edges.Length; i++)
                edges[i] = CreatePart(Root, "Edge", red).transform;
            for (int i = 0; i < handles.Length; i++)
                handles[i] = CreatePart(Root, "Resize " + i, yellow);
        }

        public void Dispose()
        {
            if (!Application.isPlaying)
            {
                if (Root) Object.DestroyImmediate(Root.gameObject);
                Object.DestroyImmediate(red);
                Object.DestroyImmediate(yellow);
                Object.DestroyImmediate(green);
                return;
            }
            if (Root) Object.Destroy(Root.gameObject);
            Object.Destroy(red);
            Object.Destroy(yellow);
            Object.Destroy(green);
        }

        public void SetSize(Vector3 size)
        {
            Size = size;
            for (int axis = 0; axis < 3; axis++)
            {
                int b = (axis + 1) % 3, c = (axis + 2) % 3;
                var scale = Vector3.one * 0.004f;
                scale[axis] = size[axis];
                for (int corner = 0; corner < 4; corner++)
                {
                    var p = Vector3.zero;
                    p[b] = size[b] * ((corner & 1) == 0 ? -0.5f : 0.5f);
                    p[c] = size[c] * ((corner & 2) == 0 ? -0.5f : 0.5f);
                    var edge = edges[axis * 4 + corner];
                    edge.localScale = scale;
                    edge.localPosition = p;
                }
            }
            for (int i = 0; i < handles.Length; i++)
            {
                var t = handles[i].transform;
                t.localPosition = LocalNormal(i) * (size[i / 2] * 0.5f);
                t.localScale = Vector3.one * 0.027f;
            }
        }

        public static Vector3 LocalNormal(int face)
        {
            var n = Vector3.zero;
            n[face / 2] = face % 2 == 0 ? -1f : 1f;
            return n;
        }

        public void Highlight(int face)
        {
            if (highlighted == face) return;
            if (highlighted >= 0) handles[highlighted].sharedMaterial = yellow;
            if (face >= 0) handles[face].sharedMaterial = green;
            highlighted = face;
        }

        public int Pick(Ray ray)
        {
            int best = -1;
            float score = float.PositiveInfinity;
            for (int i = 0; i < handles.Length; i++)
            {
                var delta = handles[i].transform.position - ray.origin;
                float depth = Vector3.Dot(delta, ray.direction);
                if (depth <= 0f) continue;
                float miss = (delta - ray.direction * depth).magnitude;
                float radius = Mathf.Clamp(0.035f * depth, 0.023f, 0.055f);
                float candidate = miss / radius + depth * 0.03f;
                if (miss <= radius && candidate < score)
                {
                    best = i;
                    score = candidate;
                }
            }
            return best;
        }

        // Move only the selected face. The opposite face stays fixed even at limits.
        public void Resize(int face, Vector3 startSize, Vector3 startCenter, float delta)
        {
            int axis = face / 2;
            float before = startSize[axis];
            startSize[axis] = Mathf.Clamp(before + delta, 0.04f, 4f);
            Root.position = startCenter + Root.rotation * LocalNormal(face) * ((startSize[axis] - before) * 0.5f);
            SetSize(startSize);
        }
    }
}
