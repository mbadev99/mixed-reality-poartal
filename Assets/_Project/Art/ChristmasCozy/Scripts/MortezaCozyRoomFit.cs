using UnityEngine;
using Unity.XR.CoreUtils;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

// Attach to the authored scene instance. The existing builder owns XR boundary
// events, panel colliders, the ceiling, light, and transparency controls.
[DisallowMultipleComponent]
public class MortezaCozyRoomFit : MonoBehaviour
{
    [SerializeField] private BoundaryRoomBuilder builder;
    private Transform roomParent;
    private Transform fittedRoom;
    private Transform[] parts;
    private Vector3[] positions;
    private Vector3[] scales;
    private bool[] active;

    private void Awake()
    {
        if (builder == null)
        {
            Debug.LogError("Configure the Cozy Room from the Tools menu.", this);
            enabled = false;
            return;
        }

        var origin = FindFirstObjectByType<XROrigin>();
        roomParent = origin != null ? origin.transform : builder.transform;
        parts = GetComponentsInChildren<Transform>(true);
        positions = new Vector3[parts.Length];
        scales = new Vector3[parts.Length];
        active = new bool[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            positions[i] = parts[i].localPosition;
            scales[i] = parts[i].localScale;
            active[i] = parts[i].gameObject.activeSelf;
        }
        foreach (Transform child in transform)
            child.gameObject.SetActive(false);
    }

    private void LateUpdate()
    {
        if (fittedRoom != null || roomParent == null)
            return;

        Transform room = roomParent.Find("VirtualRoom");
        if (room == null)
            return;

        Transform side = room.Find("Wall_Right");
        Transform front = room.Find("Wall_Front");
        if (side == null || front == null)
            return;

        float width = 2f * side.localPosition.x - side.localScale.x;
        float depth = side.localScale.z;
        transform.SetParent(roomParent, false);
        transform.SetLocalPositionAndRotation(room.localPosition, room.localRotation);
        transform.localScale = Vector3.one;

        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i] == transform) continue;
            parts[i].localPosition = positions[i];
            parts[i].localScale = scales[i];
            parts[i].gameObject.SetActive(active[i]);
        }

        Fit(transform, width, depth, side.localScale.y, room.Find("Floor") != null);
        foreach (Transform panel in room)
        {
            if ((panel.name.StartsWith("Wall_") || panel.name == "Floor")
                && panel.TryGetComponent<Renderer>(out var renderer))
                renderer.enabled = false;
        }
        fittedRoom = room;
    }

    private static void Fit(Transform cozyRoom, float width, float depth, float wallHeight, bool hasFloor)
    {
        Transform shell = cozyRoom.Find("Room Shell");
        Transform floor = shell.Find("Floor_Planks");
        FitCozyPart(floor, cozyRoom, new Vector3(width, 0f, depth), Vector3.zero, true);
        floor.gameObject.SetActive(hasFloor);

        foreach (Transform wall in shell)
        {
            if (wall == floor)
                continue;

            Bounds bounds = GetRoomBounds(wall, cozyRoom);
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



        Transform furniture = cozyRoom.Find("Furniture");
        Transform table = furniture.Find("Coffee_Table");
        Vector3 tableStart = table == null ? Vector3.zero : table.localPosition;
        Transform mug = furniture.Find("Cocoa_Mug");
        Transform globe = furniture.Find("Snow_Globe");

        foreach (Transform prop in furniture)
        {
            if (table != null && (prop == mug || prop == globe))
                continue;

            Bounds bounds = GetRoomBounds(prop, cozyRoom);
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

    private static void FitCozyPart(Transform part, Transform room, Vector3 targetSize,
        Vector3 targetPosition, bool alignTop)
    {
        Vector3 originalSize = GetRoomBounds(part, room).size;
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
        Bounds bounds = GetRoomBounds(part, room);
        Vector3 anchor = bounds.center;
        anchor.y = alignTop ? bounds.max.y : bounds.min.y;
        part.position += room.TransformVector(targetPosition - anchor);
    }

    private static Bounds GetRoomBounds(Transform part, Transform room)
    {
        Bounds bounds = new Bounds();
        bool found = false;
        foreach (Renderer renderer in part.GetComponentsInChildren<Renderer>(true))
        {
            Bounds localBounds = renderer.localBounds;
            Matrix4x4 toRoom = room.worldToLocalMatrix * renderer.localToWorldMatrix;
            for (int corner = 0; corner < 8; corner++)
            {
                Vector3 point = toRoom.MultiplyPoint3x4(new Vector3(
                    (corner & 1) == 0 ? localBounds.min.x : localBounds.max.x,
                    (corner & 2) == 0 ? localBounds.min.y : localBounds.max.y,
                    (corner & 4) == 0 ? localBounds.min.z : localBounds.max.z));
                if (!found)
                {
                    bounds = new Bounds(point, Vector3.zero);
                    found = true;
                }
                else
                    bounds.Encapsulate(point);
            }
        }

        return bounds;
    }


#if UNITY_EDITOR
    [MenuItem("Tools/PoARtal/Connect Cozy Room in Test Scene")]
    private static void Configure()
    {
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (Application.isPlaying || scene.name != "Morteza_CozyRoom_Test")
        {
            Debug.LogWarning("Open Morteza_CozyRoom_Test in Edit mode first.");
            return;
        }
        var cozy = GameObject.Find("PoARtal_CozyRoomEnvironment");
        var builderObject = GameObject.Find("RoomEnvironment");
        var builder = builderObject == null ? null : builderObject.GetComponent<BoundaryRoomBuilder>();
        if (cozy == null || builder == null || cozy.scene != scene || builder.gameObject.scene != scene
            || cozy.transform.Find("Room Shell/Floor_Planks") == null || cozy.transform.Find("Furniture") == null)
        {
            Debug.LogError("The test scene needs the active Cozy Room prefab and RoomEnvironment.");
            return;
        }

        var serialized = new SerializedObject(builder);
        var renderers = serialized.FindProperty("extraVRRenderers");
        if (renderers == null)
        {
            Debug.LogError("This setup requires the main branch BoundaryRoomBuilder.");
            return;
        }
        var fit = cozy.GetComponent<MortezaCozyRoomFit>();
        if (fit == null) fit = Undo.AddComponent<MortezaCozyRoomFit>(cozy);
        Undo.RecordObject(fit, "Assign room builder");
        fit.builder = builder;
        PrefabUtility.RecordPrefabInstancePropertyModifications(fit);
        foreach (Renderer item in cozy.transform.Find("Room Shell").GetComponentsInChildren<Renderer>(true))
        {
            bool exists = false;
            for (int i = 0; i < renderers.arraySize; i++)
                if (renderers.GetArrayElementAtIndex(i).objectReferenceValue == item) exists = true;
            if (exists) continue;
            int index = renderers.arraySize++;
            renderers.GetArrayElementAtIndex(index).objectReferenceValue = item;
        }
        serialized.FindProperty("extraExpansion").floatValue = 0f;
        serialized.ApplyModifiedProperties();
        EditorSceneManager.MarkSceneDirty(scene);
        Debug.Log("Cozy Room connected. Save the test scene and press Play.", cozy);
    }
#endif
}
