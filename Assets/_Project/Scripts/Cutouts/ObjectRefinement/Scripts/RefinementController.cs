using System;
using UnityEngine;

public class RefinementController : MonoBehaviour
{
    [Header("References")]
    [SerializeField]
    private CutoutSelectionManager selectionManager;

    [SerializeField]
    private MobileSAMSegmenter segmenter;

    [Header("Current Selection")]
    [SerializeField]
    private SelectableCutout selectedCutout;

    public event Action<SelectableCutout> RefinementRequested;

    public event Action<SelectableCutout, Texture2D>
        SegmentationCompleted;

    private void OnEnable()
    {
        if (selectionManager == null)
            selectionManager =
                FindFirstObjectByType<CutoutSelectionManager>();

        if (selectionManager == null)
        {
            Debug.LogError("[AI] Selection manager missing.");
            return;
        }

        selectionManager.OnSelectionChanged += OnSelection;

        OnSelection(selectionManager.SelectedCutout);
    }

    private void OnDisable()
    {
        if (selectionManager != null)
            selectionManager.OnSelectionChanged -= OnSelection;
    }

    private void OnSelection(SelectableCutout cutout)
    {
        selectedCutout = cutout;
    }

    public void RefineSelectedCutout()
    {
        if (selectedCutout == null)
        {
            Debug.LogWarning("[AI] Select a cutout first.");
            return;
        }

        Refine(selectedCutout);
    }

    public void Refine(SelectableCutout cutout)
    {
        if (cutout == null)
            return;

        if (RefinementRequested == null)
        {
            Debug.LogWarning(
                "[AI] Camera provider not connected yet."
            );
            return;
        }

        RefinementRequested.Invoke(cutout);
    }

    public void ProcessFrame(
        SelectableCutout cutout,
        Texture2D image,
        Vector2 normalizedPoint)
    {
        if (cutout == null || image == null || segmenter == null)
            return;

        if (!image.isReadable)
        {
            Debug.LogError("[AI] Camera texture is not readable.");
            return;
        }

        if (normalizedPoint.x < 0 || normalizedPoint.x > 1 ||
            normalizedPoint.y < 0 || normalizedPoint.y > 1)
            return;

        segmenter.SetImage(image);
        segmenter.Segment(normalizedPoint);

        if (segmenter.Mask != null)
        {
            SegmentationCompleted?.Invoke(
                cutout, segmenter.Mask
            );
        }
    }
}