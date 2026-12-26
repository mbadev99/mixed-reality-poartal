using UnityEngine;

public class CutoutRegionReader : MonoBehaviour
{
    [SerializeField]
    private CutoutSelectionManager selectionManager;

    [Header("Detected Cutout")]
    [SerializeField] private SelectableCutout currentCutout;
    [SerializeField] private string cutoutType;
    [SerializeField] private Vector3 position;
    [SerializeField] private Vector3 rotation;
    [SerializeField] private Vector3 scale;

    private void OnEnable()
    {
        if (selectionManager == null)
        {
            selectionManager =
                FindFirstObjectByType<CutoutSelectionManager>();
        }

        if (selectionManager == null)
        {
            Debug.LogWarning("Selection Manager not found.");
            return;
        }

        selectionManager.OnSelectionChanged += ReadCutout;

        ReadCutout(selectionManager.SelectedCutout);
    }

    private void OnDisable()
    {
        if (selectionManager != null)
            selectionManager.OnSelectionChanged -= ReadCutout;
    }

    private void ReadCutout(SelectableCutout cutout)
    {
        currentCutout = cutout;

        if (cutout == null)
        {
            cutoutType = "None";
            position = rotation = scale = Vector3.zero;
            return;
        }

        cutoutType = cutout.VolumeTool != null
            ? "3D Cutout"
            : "2D Cutout";

        Transform target = cutout.transform;

        position = target.position;
        rotation = target.eulerAngles;
        scale = target.lossyScale;

        Debug.Log($"[Refinement] {cutoutType} selected");
        Debug.Log($"Position: {position}");
        Debug.Log($"Rotation: {rotation}");
        Debug.Log($"Scale: {scale}");
    }
}