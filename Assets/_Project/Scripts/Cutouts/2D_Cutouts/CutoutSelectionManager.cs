using System;
using UnityEngine;
using UnityEngine.InputSystem;

[DisallowMultipleComponent]
public class CutoutSelectionManager : MonoBehaviour
{
    [Header("Selection Settings")]
    [SerializeField] private float maxSelectionDistance = 12f;
    [SerializeField] private LayerMask selectionLayer = ~0;

    private CutoutResizeController resizeController;
    private RoomCalibrator roomCalibrator;
    private InputAction selectCutoutAction;

    public SelectableCutout SelectedCutout { get; private set; }

    public event Action<SelectableCutout> OnSelectionChanged;

    private void Awake()
    {
        resizeController = GetComponent<CutoutResizeController>();

        selectCutoutAction = new InputAction(
            name: "SelectCutout",
            type: InputActionType.Button,
            binding: "<XRController>{RightHand}/primaryButton"
        );
    }

    private void Start()
    {
        if (roomCalibrator == null)
            roomCalibrator = FindFirstObjectByType<RoomCalibrator>();
    }

    private void OnEnable()
    {
        selectCutoutAction?.Enable();
    }

    private void OnDisable()
    {
        selectCutoutAction?.Disable();
        ClearSelection();
    }

    private void OnDestroy()
    {
        selectCutoutAction?.Dispose();
    }

    private void Update()
    {
        if (roomCalibrator != null && roomCalibrator.IsCalibrating)
        {
            if (SelectedCutout != null)
                ClearSelection();
            return;
        }

        if (selectCutoutAction == null)
            return;

        if (selectCutoutAction.WasPressedThisFrame())
        {
            HandleSelection();
        }
    }

    // A confirms a pending drawing before it can select an existing cutout.
    public System.Action ConfirmDraft { private get; set; }

    private void HandleSelection()
    {
        if (ConfirmDraft != null)
        {
            ConfirmDraft();
            return;
        }

        // A exits resize mode completely.
        if (resizeController != null &&
            resizeController.IsResizing)
        {
            resizeController.ConfirmResize();
            ClearSelection();
            return;
        }

        Ray ray = new Ray(
            transform.position,
            transform.forward
        );

        SelectableCutout target = FindCutout(ray);

        if (target == null || target == SelectedCutout)
        {
            ClearSelection();
            return;
        }

        SelectCutout(target);
    }

    private SelectableCutout FindCutout(Ray ray)
    {
        RaycastHit[] hits = Physics.RaycastAll(
            ray,
            maxSelectionDistance,
            selectionLayer,
            QueryTriggerInteraction.Collide
        );

        Array.Sort(
            hits,
            (a, b) => a.distance.CompareTo(b.distance)
        );

        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == null)
                continue;

            SelectableCutout cutout =
                hit.collider.GetComponentInParent<SelectableCutout>();

            if (cutout != null)
                return cutout;

            // Ignore unrelated trigger colliders.
            if (hit.collider.isTrigger)
                continue;

            // A solid object blocks selection behind it.
            break;
        }

        return null;
    }

    public void SelectCutout(SelectableCutout cutout)
    {
        if (SelectedCutout == cutout)
            return;

        if (SelectedCutout != null)
            SelectedCutout.SetSelected(false);

        SelectedCutout = cutout;

        if (SelectedCutout != null)
            SelectedCutout.SetSelected(true);

        OnSelectionChanged?.Invoke(SelectedCutout);
    }

    public void ClearSelection()
    {
        SelectCutout(null);
    }
}