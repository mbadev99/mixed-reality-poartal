using System.Collections.Generic;
using UnityEngine;
using Unity.XR.CoreUtils;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

// Adapts the authored Cozy Room prefab to the calibrated VirtualRoom dimensions in real time.
[DisallowMultipleComponent]
public class MortezaCozyRoomFit : MonoBehaviour
{
    [SerializeField] private BoundaryRoomBuilder builder;
    [SerializeField] private RoomCalibrator calibrator;

    private Transform[] parts;
    private Vector3[] positions;
    private Vector3[] scales;
    private bool[] active;

    private readonly Dictionary<Transform, Bounds> initialLocalBounds = new Dictionary<Transform, Bounds>();
    private readonly Dictionary<Transform, Renderer[]> cachedRenderers = new Dictionary<Transform, Renderer[]>();

    private bool hasInitializedSnapshot;
    private bool hasRegisteredRenderers;

    private void Awake()
    {
        if (builder == null)
            builder = FindFirstObjectByType<BoundaryRoomBuilder>();
        if (calibrator == null)
            calibrator = FindFirstObjectByType<RoomCalibrator>();

        if (builder == null)
        {
            Debug.LogError("[MortezaCozyRoomFit] BoundaryRoomBuilder not found in scene.", this);
            enabled = false;
            return;
        }

        CaptureInitialSnapshot();
        DisableCozyColliders();

        // Keep children hidden until initial room calibration data is applied
        foreach (Transform child in transform)
            child.gameObject.SetActive(false);
    }

    private void Start()
    {
        if (builder == null) return;

        if (calibrator != null)
        {
            calibrator.OnRoomUpdated += HandleRoomUpdated;
            calibrator.OnCalibrationConfirmed += HandleRoomUpdated;
        }

        builder.EnsureRoomHierarchyBuilt();
        RegisterAllCozyRenderers();

        // If no calibrator is present, fit immediately to default room dimensions
        if (calibrator == null)
        {
            HandleRoomUpdated(builder.CurrentRoomData);
        }
    }

    private void OnDestroy()
    {
        if (calibrator != null)
        {
            calibrator.OnRoomUpdated -= HandleRoomUpdated;
            calibrator.OnCalibrationConfirmed -= HandleRoomUpdated;
        }
    }

    private void CaptureInitialSnapshot()
    {
        if (hasInitializedSnapshot) return;

        parts = GetComponentsInChildren<Transform>(true);
        positions = new Vector3[parts.Length];
        scales = new Vector3[parts.Length];
        active = new bool[parts.Length];

        for (int i = 0; i < parts.Length; i++)
        {
            Transform part = parts[i];
            positions[i] = part.localPosition;
            scales[i] = part.localScale;
            active[i] = part.gameObject.activeSelf;

            if (part != transform)
            {
                Renderer[] rends = part.GetComponentsInChildren<Renderer>(true);
                cachedRenderers[part] = rends;
                initialLocalBounds[part] = ComputeBoundsInSpace(rends, transform);
            }
        }

        hasInitializedSnapshot = true;
    }

    /// <summary>
    /// Disables colliders on decorative FBX walls and furniture so PortalDrawer raycasts
    /// hit only the flat VirtualRoom wall colliders cleanly.
    /// </summary>
    private void DisableCozyColliders()
    {
        Collider[] colliders = GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < colliders.Length; i++)
        {
            colliders[i].enabled = false;
        }
    }

    private void RegisterAllCozyRenderers()
    {
        if (hasRegisteredRenderers || builder == null) return;

        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] != transform)
                parts[i].gameObject.SetActive(active[i]);
        }

        builder.RegisterObjectRenderers(gameObject);
        hasRegisteredRenderers = true;

        if (calibrator != null && calibrator.IsCalibrating)
        {
            foreach (Transform child in transform)
                child.gameObject.SetActive(false);
        }
    }

    private void HandleRoomUpdated(RoomCalibrationData data)
    {
        if (builder == null) return;

        builder.EnsureRoomHierarchyBuilt();
        Transform room = builder.RoomRoot;
        if (room == null) return;

        CaptureInitialSnapshot();
        if (!hasRegisteredRenderers)
            RegisterAllCozyRenderers();

        transform.SetParent(room, false);
        transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
        transform.localScale = Vector3.one;

        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == transform) continue;
            parts[i].localPosition = positions[i];
            parts[i].localScale = scales[i];
            parts[i].gameObject.SetActive(active[i]);
        }

        float h = data.wallHeight > 0.5f ? data.wallHeight : builder.WallHeight;
        bool hasFloor = room.Find("Floor") != null;
        Fit(transform, data.width, data.depth, h, hasFloor);

        // Hide plain box wall/floor meshes while keeping their flat colliders active for PortalDrawer
        foreach (Transform panel in room)
        {
            if ((panel.name.StartsWith("Wall_") || panel.name == "Floor")
                && panel.TryGetComponent<Renderer>(out var renderer))
            {
                renderer.enabled = false;
            }
        }
    }

    private void Fit(Transform cozyRoom, float width, float depth, float wallHeight, bool hasFloor)
    {
        Transform shell = cozyRoom.Find("Room Shell");
        if (shell != null)
        {
            Transform floor = shell.Find("Floor_Planks");
            if (floor != null)
            {
                FitCozyPart(floor, cozyRoom, new Vector3(width, 0f, depth), Vector3.zero, true);
                floor.gameObject.SetActive(hasFloor);
            }

            foreach (Transform wall in shell)
            {
                if (wall == floor)
                    continue;

                Bounds bounds = GetCachedInitialBounds(wall, cozyRoom);
                Vector3 center = bounds.center;
                center.y = 0f;
                bool runsAlongDepth = bounds.size.z > bounds.size.x;
                Vector3 size;
                if (runsAlongDepth)
                {
                    center.x = Mathf.Sign(center.x) * width * 0.5f;
                    size = new Vector3(0f, wallHeight, depth);
                }
                else
                {
                    center.z = Mathf.Sign(center.z) * depth * 0.5f;
                    size = new Vector3(width, wallHeight, 0f);
                }

                FitCozyPart(wall, cozyRoom, size, center, false);
            }
        }

        Transform furniture = cozyRoom.Find("Furniture");
        if (furniture != null)
        {
            Transform table = furniture.Find("Coffee_Table");
            Vector3 tableStart = table == null ? Vector3.zero : table.localPosition;
            Transform mug = furniture.Find("Cocoa_Mug");
            Transform globe = furniture.Find("Snow_Globe");

            foreach (Transform prop in furniture)
            {
                if (table != null && (prop == mug || prop == globe))
                    continue;

                Bounds bounds = GetCachedInitialBounds(prop, cozyRoom);
                if (bounds.size.x > width || bounds.size.z > depth)
                {
                    prop.gameObject.SetActive(false);
                    continue;
                }

                float x = Mathf.Clamp(bounds.center.x * width / 5f,
                    -width * 0.5f + bounds.extents.x, width * 0.5f - bounds.extents.x);
                float z = Mathf.Clamp(bounds.center.z * depth / 4f,
                    -depth * 0.5f + bounds.extents.z, depth * 0.5f - bounds.extents.z);
                prop.localPosition += new Vector3(x - bounds.center.x, 0f, z - bounds.center.z);
            }

            if (table != null)
            {
                Vector3 tableOffset = table.localPosition - tableStart;
                MoveTableProp(mug, tableOffset, table.gameObject.activeSelf);
                MoveTableProp(globe, tableOffset, table.gameObject.activeSelf);
            }
        }

        Transform window = cozyRoom.Find("Window Side Reference");
        if (window != null)
            window.localPosition = new Vector3(-width * 0.5f + 0.06f, wallHeight * 0.5f, 0f);
    }

    private static void MoveTableProp(Transform prop, Vector3 offset, bool visible)
    {
        if (prop == null)
            return;

        prop.localPosition += offset;
        prop.gameObject.SetActive(visible);
    }

    private void FitCozyPart(Transform part, Transform room, Vector3 targetSize,
        Vector3 targetPosition, bool alignTop)
    {
        Vector3 originalSize = GetCachedInitialBounds(part, room).size;
        Vector3 scale = part.localScale;
        Quaternion localRotation = Quaternion.Inverse(room.rotation) * part.rotation;
        for (int axis = 0; axis < 3; axis++)
        {
            Vector3 localAxis = Vector3.zero;
            localAxis[axis] = 1f;
            Vector3 direction = localRotation * localAxis;
            int roomAxis = 0;
            for (int i = 1; i < 3; i++)
            {
                if (Mathf.Abs(direction[i]) > Mathf.Abs(direction[roomAxis]))
                    roomAxis = i;
            }

            if (targetSize[roomAxis] > 0f && originalSize[roomAxis] > 0.001f)
                scale[axis] *= targetSize[roomAxis] / originalSize[roomAxis];
        }

        part.localScale = scale;

        Renderer[] rends = cachedRenderers.TryGetValue(part, out var r) ? r : part.GetComponentsInChildren<Renderer>(true);
        Bounds bounds = ComputeBoundsInSpace(rends, room);
        Vector3 anchor = bounds.center;
        anchor.y = alignTop ? bounds.max.y : bounds.min.y;
        part.position += room.TransformVector(targetPosition - anchor);
    }

    private Bounds GetCachedInitialBounds(Transform part, Transform room)
    {
        if (initialLocalBounds.TryGetValue(part, out Bounds cached))
            return cached;

        Renderer[] rends = cachedRenderers.TryGetValue(part, out var r) ? r : part.GetComponentsInChildren<Renderer>(true);
        return ComputeBoundsInSpace(rends, room);
    }

    private static Bounds ComputeBoundsInSpace(Renderer[] renderers, Transform targetSpace)
    {
        Bounds bounds = new Bounds();
        bool found = false;
        Matrix4x4 worldToTarget = targetSpace.worldToLocalMatrix;

        for (int r = 0; r < renderers.Length; r++)
        {
            Renderer renderer = renderers[r];
            if (renderer == null) continue;

            Bounds localBounds = renderer.localBounds;
            Matrix4x4 toTarget = worldToTarget * renderer.localToWorldMatrix;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 point = toTarget.MultiplyPoint3x4(new Vector3(
                    (corner & 1) == 0 ? localBounds.min.x : localBounds.max.x,
                    (corner & 2) == 0 ? localBounds.min.y : localBounds.max.y,
                    (corner & 4) == 0 ? localBounds.min.z : localBounds.max.z));
                if (!found)
                {
                    bounds = new Bounds(point, Vector3.zero);
                    found = true;
                }
                else
                {
                    bounds.Encapsulate(point);
                }
            }
        }

        return bounds;
    }

#if UNITY_EDITOR
    [MenuItem("Tools/PoARtal/Connect Cozy Room in Active Scene")]
    private static void Configure()
    {
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (Application.isPlaying)
        {
            Debug.LogWarning("Switch to Edit mode first.");
            return;
        }
        var cozy = GameObject.Find("PoARtal_CozyRoomEnvironment");
        var builderObject = GameObject.Find("RoomEnvironment");
        var builder = builderObject == null ? null : builderObject.GetComponent<BoundaryRoomBuilder>();
        if (cozy == null || builder == null || cozy.scene != scene || builder.gameObject.scene != scene)
        {
            Debug.LogError("The active scene needs both PoARtal_CozyRoomEnvironment and RoomEnvironment.");
            return;
        }

        var fit = cozy.GetComponent<MortezaCozyRoomFit>();
        if (fit == null) fit = Undo.AddComponent<MortezaCozyRoomFit>(cozy);
        Undo.RecordObject(fit, "Assign room builder");
        fit.builder = builder;
        fit.calibrator = builderObject.GetComponent<RoomCalibrator>();
        PrefabUtility.RecordPrefabInstancePropertyModifications(fit);

        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("Cozy Room connected to BoundaryRoomBuilder and RoomCalibrator.", cozy);
    }
#endif
}