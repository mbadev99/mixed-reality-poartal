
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

    public PoARtal.Cutouts.VolumePassthrough VolumeTool { get; private set; }

    public void InitializeVolume(Material outlineMaterial, PoARtal.Cutouts.VolumePassthrough owner)
    {
        VolumeTool = owner;
        Initialize(outlineMaterial, null);
    }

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
            VolumeTool ? Vector3.one : new Vector3(1f, 1f, 0.004f);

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
        selectionOutline.loop = !VolumeTool;
        selectionOutline.positionCount = VolumeTool ? boxEdges.Length : 4;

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

    // Connect all twelve edges in one continuous line, retracing two sides.
    private static readonly int[] boxEdges = { 0,1,3,2,0,4,5,1,5,7,3,7,6,2,6,4 };

    private void UpdateOutline()
    {
        if (selectionOutline == null)
            return;

        if (VolumeTool)
        {
            for (int i = 0; i < boxEdges.Length; i++)
            {
                int corner = boxEdges[i];
                var local = new Vector3(corner & 1, (corner >> 1) & 1, (corner >> 2) & 1) - Vector3.one * .5f;
                selectionOutline.SetPosition(i, transform.TransformPoint(local));
            }
            return;
        }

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
