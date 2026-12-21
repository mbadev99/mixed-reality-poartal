
using UnityEngine;

[DisallowMultipleComponent]
public class CutoutResizeController : MonoBehaviour
{
    [Header("Resize References")]
    [SerializeField] private GameObject resizeHandlePrefab;

    [Header("Resize Settings")]
    [SerializeField] private float minCutoutSize = 0.08f;
    [SerializeField] private float handleSurfaceOffset = 0.02f;

    private SelectableCutout currentCutout;

    private readonly CutoutResizeHandle[] handles =
        new CutoutResizeHandle[4];

    private static readonly Vector2[] cornerSigns =
    {
        new Vector2(-1f, -1f),
        new Vector2( 1f, -1f),
        new Vector2(-1f,  1f),
        new Vector2( 1f,  1f)
    };

    private CutoutResizeHandle hoveredHandle;

    private int draggedCorner = -1;

    private Vector3 fixedCorner;
    private Vector3 resizeRight;
    private Vector3 resizeUp;

    private Plane resizePlane;
    private Vector3 dragOffset;

    public bool IsResizing => currentCutout != null;

    public bool IsDragging => draggedCorner >= 0;

    public bool OwnsVolume(PoARtal.Cutouts.VolumePassthrough owner) =>
        currentCutout && currentCutout.VolumeTool == owner;

    public void ConfirmResize()
    {
        if (currentCutout && currentCutout.VolumeTool)
        {
            currentCutout.VolumeTool.FinishResize(true);
            currentCutout = null;
        }
        EndResize();
    }

    public bool BeginResize(SelectableCutout cutout)
    {
        if (!cutout || (!cutout.VolumeTool && !resizeHandlePrefab))
            return false;

        EndResize();

        if (cutout.VolumeTool)
        {
            if (!cutout.VolumeTool.BeginResize(cutout.transform)) return false;
            currentCutout = cutout;
            return true;
        }

        currentCutout = cutout;

        for (int i = 0; i < handles.Length; i++)
        {
            GameObject handleObject =
                Instantiate(resizeHandlePrefab);

            handleObject.name = "ResizeHandle_" + i;

            CutoutResizeHandle handle =
                handleObject.GetComponent<CutoutResizeHandle>();

            if (handle == null)
            {
                Destroy(handleObject);
                EndResize();

                Debug.LogError(
                    "ResizeHandle prefab is missing its component."
                );

                return false;
            }

            handles[i] = handle;
            handle.Initialize(i);
        }

        UpdateHandlePositions();

        return true;
    }

    private void UpdateHandlePositions()
    {
        if (currentCutout == null)
            return;

        Transform cutout = currentCutout.transform;

        for (int i = 0; i < handles.Length; i++)
        {
            if (handles[i] == null)
                continue;

            Vector2 sign = cornerSigns[i];

            Vector3 cornerPosition =
                cutout.TransformPoint(
                    new Vector3(
                        sign.x * 0.5f,
                        sign.y * 0.5f,
                        0f
                    )
                );

            cornerPosition -=
                cutout.forward * handleSurfaceOffset;

            handles[i].transform.SetPositionAndRotation(
                cornerPosition,
                cutout.rotation
            );
        }
    }

    public void SetHoveredHandle(
        CutoutResizeHandle handle)
    {
        if (handle != null && !OwnsHandle(handle))
            handle = null;

        if (hoveredHandle == handle)
            return;

        if (hoveredHandle != null)
            hoveredHandle.SetHover(false);

        hoveredHandle = handle;

        if (hoveredHandle != null)
            hoveredHandle.SetHover(true);
    }

    public bool OwnsHandle(CutoutResizeHandle handle)
    {
        if (handle == null)
            return false;

        foreach (CutoutResizeHandle item in handles)
        {
            if (item == handle)
                return true;
        }

        return false;
    }

    public bool StartDrag(
        CutoutResizeHandle handle,
        Ray ray)
    {
        if (!IsResizing || !OwnsHandle(handle))
            return false;

        if (IsDragging)
            return false;

        Transform cutout = currentCutout.transform;

        int cornerIndex = handle.CornerIndex;
        int oppositeCorner = 3 - cornerIndex;

        Vector2 oppositeSign =
            cornerSigns[oppositeCorner];

        fixedCorner = cutout.TransformPoint(
            new Vector3(
                oppositeSign.x * 0.5f,
                oppositeSign.y * 0.5f,
                0f
            )
        );

        resizeRight = cutout.right;
        resizeUp = cutout.up;

        resizePlane = new Plane(
            cutout.forward,
            cutout.position
        );

        if (!resizePlane.Raycast(ray, out float distance))
            return false;

        Vector2 selectedSign = cornerSigns[cornerIndex];

        Vector3 draggedPosition = cutout.TransformPoint(
            new Vector3(
                selectedSign.x * 0.5f,
                selectedSign.y * 0.5f,
                0f
            )
        );

        dragOffset =
            draggedPosition - ray.GetPoint(distance);

        draggedCorner = cornerIndex;

        SetHoveredHandle(handle);

        return true;
    }

    public void UpdateDrag(Ray ray)
    {
        if (!IsResizing || !IsDragging)
            return;

        if (!resizePlane.Raycast(ray, out float distance))
            return;

        if (distance > 12f)
            return;

        Vector3 targetPoint =
            ray.GetPoint(distance) + dragOffset;

        Collider surface =
    currentCutout.SurfaceCollider;

        if (surface != null)
        {
            Vector3 clampedPoint =
                surface.ClosestPoint(targetPoint);

            targetPoint =
                resizePlane.ClosestPointOnPlane(clampedPoint);
        }

        Vector3 difference = targetPoint - fixedCorner;

        Vector2 sign = cornerSigns[draggedCorner];

        float newWidth = Mathf.Max(
            minCutoutSize,
            Vector3.Dot(difference, resizeRight) * sign.x
        );

        float newHeight = Mathf.Max(
            minCutoutSize,
            Vector3.Dot(difference, resizeUp) * sign.y
        );

        Vector3 newCorner =
            fixedCorner
            + resizeRight * (newWidth * sign.x)
            + resizeUp * (newHeight * sign.y);

        Vector3 newCenter =
            (fixedCorner + newCorner) * 0.5f;

        Transform cutout = currentCutout.transform;

        cutout.position = newCenter;

        cutout.localScale = new Vector3(
            newWidth,
            newHeight,
            cutout.localScale.z
        );

        UpdateHandlePositions();
    }

    public void FinishDrag()
    {
        draggedCorner = -1;

        SetHoveredHandle(null);
    }

    public void EndResize()
    {
        if (currentCutout && currentCutout.VolumeTool)
            currentCutout.VolumeTool.FinishResize(false);
        FinishDrag();

        for (int i = 0; i < handles.Length; i++)
        {
            if (handles[i] != null)
            {
                handles[i].gameObject.SetActive(false);

                Destroy(handles[i].gameObject);
            }

            handles[i] = null;
        }

        currentCutout = null;
    }

    private void OnDisable()
    {
        EndResize();
    }
}
