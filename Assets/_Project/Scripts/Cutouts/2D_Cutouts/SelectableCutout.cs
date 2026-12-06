
using UnityEngine;

[DisallowMultipleComponent]
public class SelectableCutout : MonoBehaviour
{
    [Header("Selection Appearance")]
    [SerializeField]
    private Color outlineColor =
        new Color(0.33f, 0.91f, 0.71f, 1f);

    [SerializeField] private float outlineWidth = 0.008f;
    [SerializeField] private float outlineOffset = 0.003f;

    private BoxCollider selectionCollider;
    private LineRenderer selectionOutline;

    public bool IsSelected { get; private set; }

    public Collider SurfaceCollider { get; private set; }

    public void Initialize(Material outlineMaterial, Collider surfaceCollider)
    {
        if (selectionCollider != null)
            return;

        SurfaceCollider = surfaceCollider;
        CreateSelectionCollider();
        CreateOutline(outlineMaterial);

        SetSelected(false);
    }

    private void CreateSelectionCollider()
    {
        selectionCollider = gameObject.AddComponent<BoxCollider>();

        selectionCollider.center = Vector3.zero;

        selectionCollider.size =
            new Vector3(1f, 1f, 0.004f);

        selectionCollider.isTrigger = true;
    }

    private void CreateOutline(Material outlineMaterial)
    {
        GameObject outlineObject =
            new GameObject("SelectionOutline");

        outlineObject.transform.SetParent(transform, false);

        selectionOutline =
            outlineObject.AddComponent<LineRenderer>();

        selectionOutline.useWorldSpace = true;
        selectionOutline.loop = true;
        selectionOutline.positionCount = 4;

        selectionOutline.startWidth = outlineWidth;
        selectionOutline.endWidth = outlineWidth;

        selectionOutline.startColor = outlineColor;
        selectionOutline.endColor = outlineColor;

        selectionOutline.numCornerVertices = 2;

        if (outlineMaterial != null)
            selectionOutline.sharedMaterial = outlineMaterial;

        UpdateOutline();

        selectionOutline.enabled = false;
    }

    public void SetSelected(bool selected)
    {
        IsSelected = selected;

        if (selectionOutline == null)
            return;

        if (selected)
            UpdateOutline();

        selectionOutline.enabled = selected;
    }

    private void LateUpdate()
    {
        if (IsSelected)
            UpdateOutline();
    }

    private void UpdateOutline()
    {
        if (selectionOutline == null)
            return;

        Vector3 offset =
            -transform.forward * outlineOffset;

        selectionOutline.SetPosition(
            0,
            transform.TransformPoint(
                new Vector3(-0.5f, -0.5f, 0f)
            ) + offset
        );

        selectionOutline.SetPosition(
            1,
            transform.TransformPoint(
                new Vector3(-0.5f, 0.5f, 0f)
            ) + offset
        );

        selectionOutline.SetPosition(
            2,
            transform.TransformPoint(
                new Vector3(0.5f, 0.5f, 0f)
            ) + offset
        );

        selectionOutline.SetPosition(
            3,
            transform.TransformPoint(
                new Vector3(0.5f, -0.5f, 0f)
            ) + offset
        );
    }
}
