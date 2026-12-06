
using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
public class VRMenuManager : MonoBehaviour
{
    public enum CutoutTool
    {
        TwoD,
        ThreeD,
        Tracking
    }

    [Header("Scene References")]
    [SerializeField] private BoundaryRoomBuilder roomBuilder;
    [SerializeField] private PortalDrawer portalDrawer;

    [Header("Transparency Toggle Button")]
    [SerializeField] private VRMenuButton modeButton;
    [SerializeField] private TMP_Text modeButtonLabel;

    [SerializeField]
    private Color normalModeButtonColor =
        new Color(0.16f, 0.45f, 0.85f, 0.95f);

    [SerializeField]
    private Color transparentModeButtonColor =
        new Color(0.15f, 0.65f, 0.45f, 0.95f);

    [Header("Tool Selector")]
    [SerializeField] private VRMenuButton toolSelectorButton;
    [SerializeField] private TMP_Text toolSelectorLabel;
    [SerializeField] private GameObject toolDrawer;

    [Header("Tool Buttons")]
    [SerializeField] private VRMenuButton tool2DButton;
    [SerializeField] private VRMenuButton tool3DButton;
    [SerializeField] private VRMenuButton trackingButton;

    [Header("Tool Icons")]
    [SerializeField] private Image toolSelectorIcon;
    [SerializeField] private Sprite icon2D;
    [SerializeField] private Sprite icon3D;
    [SerializeField] private Sprite iconTracking;

    [Header("View Icons")]
    [SerializeField] private Image eyeIcon;
    [SerializeField] private Sprite virtualRoomIcon;
    [SerializeField] private Sprite transparentRoomIcon;

    [Header("Tool Colors")]
    [SerializeField]
    private Color selectedToolColor =
        new Color(0.23f, 0.40f, 0.43f, 1f);

    [SerializeField]
    private Color unselectedToolColor =
        new Color(0.18f, 0.22f, 0.28f, 0.95f);

    [Header("Floating Bar Position")]
    [SerializeField] private bool followUser = true;
    [SerializeField] private float distanceFromHead = 0.9f;
    [SerializeField] private float heightOffset = -0.32f;
    [SerializeField] private float followAngleThreshold = 55f;
    [SerializeField] private float followSpeed = 5f;

    private Transform headTransform;
    private Vector3 targetPosition;
    private Quaternion targetRotation;
    private bool initializedPosition;
    private bool isTransparentMode;
    private bool isToolDrawerOpen;

    public CutoutTool SelectedTool { get; private set; }
        = CutoutTool.TwoD;

    public bool IsTransparentMode => isTransparentMode;

    public event Action<CutoutTool> OnToolChanged;

    private void Start()
    {
        // Automatically find independent scene systems.
        if (roomBuilder == null)
            roomBuilder = FindFirstObjectByType<BoundaryRoomBuilder>();

        if (portalDrawer == null)
            portalDrawer = FindFirstObjectByType<PortalDrawer>();

        if (Camera.main != null)
            headTransform = Camera.main.transform;

        // Initial menu state.
        isTransparentMode = false;

        SetToolDrawerOpen(false);
        ApplyMode();
        ApplySelectedTool();
    }

    private void LateUpdate()
    {
        if (!followUser || headTransform == null)
            return;

        Vector3 flatForward =
            Vector3.ProjectOnPlane(
                headTransform.forward,
                Vector3.up
            ).normalized;

        if (flatForward.sqrMagnitude < 0.001f)
            flatForward = Vector3.forward;

        if (!initializedPosition)
        {
            UpdateTargetTransform(flatForward);

            transform.position = targetPosition;
            transform.rotation = targetRotation;

            initializedPosition = true;
            return;
        }

        Vector3 dirToMenu =
            Vector3.ProjectOnPlane(
                transform.position - headTransform.position,
                Vector3.up
            ).normalized;

        float angle = Vector3.Angle(flatForward, dirToMenu);

        if (angle > followAngleThreshold)
            UpdateTargetTransform(flatForward);

        transform.position = Vector3.Lerp(
            transform.position,
            targetPosition,
            Time.deltaTime * followSpeed
        );

        transform.rotation = Quaternion.Slerp(
            transform.rotation,
            targetRotation,
            Time.deltaTime * followSpeed
        );
    }

    private void UpdateTargetTransform(Vector3 flatForward)
    {
        targetPosition =
            headTransform.position +
            flatForward * distanceFromHead +
            Vector3.up * heightOffset;

        Vector3 lookDir =
            (targetPosition - headTransform.position).normalized;

        targetRotation =
            Quaternion.LookRotation(lookDir, Vector3.up);
    }

    // -----------------------------
    // Room transparency
    // -----------------------------

    public void ToggleTransparencyMode()
    {
        isTransparentMode = !isTransparentMode;
        ApplyMode();
    }


    private void ApplyMode()
    {
        if (roomBuilder != null)
            roomBuilder.SetRoomTransparent(isTransparentMode);

        if (modeButtonLabel != null)
            modeButtonLabel.text = "View";

        if (modeButton != null)
        {
            modeButton.SetBaseColor(
                isTransparentMode
                    ? transparentModeButtonColor
                    : normalModeButtonColor
            );
        }

        if (eyeIcon != null)
        {
            Sprite selectedIcon = isTransparentMode
                ? transparentRoomIcon
                : virtualRoomIcon;

            if (selectedIcon != null)
                eyeIcon.sprite = selectedIcon;
        }
    }


    // -----------------------------
    // Tool drawer
    // -----------------------------

    public void ToggleToolDrawer()
    {
        SetToolDrawerOpen(!isToolDrawerOpen);
    }

    private void SetToolDrawerOpen(bool open)
    {
        isToolDrawerOpen = open;

        if (toolDrawer != null)
        {
            toolDrawer.SetActive(open);

            if (open)
            {
                Canvas.ForceUpdateCanvases();

                foreach (VRMenuButton button in
                    toolDrawer.GetComponentsInChildren<VRMenuButton>())
                {
                    button.FitColliderToRect();
                }
            }
        }
    }

    // -----------------------------
    // Tool selection
    // -----------------------------

    public void Select2DTool()
    {
        SelectTool(CutoutTool.TwoD);
    }

    public void Select3DTool()
    {
        SelectTool(CutoutTool.ThreeD);
    }

    public void SelectTrackingTool()
    {
        SelectTool(CutoutTool.Tracking);
    }

    private void SelectTool(CutoutTool tool)
    {
        bool changed = SelectedTool != tool;

        SelectedTool = tool;

        ApplySelectedTool();
        SetToolDrawerOpen(false);

        if (changed)
            OnToolChanged?.Invoke(SelectedTool);
    }


    private void ApplySelectedTool()
    {
        // Only 2D drawing is available in Level 1.
        if (portalDrawer != null)
        {
            portalDrawer.SetDrawingEnabled(
                SelectedTool == CutoutTool.TwoD
            );
        }

        string label = "2D";
        Sprite selectedIcon = icon2D;

        switch (SelectedTool)
        {
            case CutoutTool.TwoD:
                label = "2D";
                selectedIcon = icon2D;
                break;

            case CutoutTool.ThreeD:
                label = "3D";
                selectedIcon = icon3D;
                break;

            case CutoutTool.Tracking:
                label = "Track";
                selectedIcon = iconTracking;
                break;
        }

        if (toolSelectorLabel != null)
            toolSelectorLabel.text = label;

        if (toolSelectorIcon != null && selectedIcon != null)
            toolSelectorIcon.sprite = selectedIcon;

        UpdateToolButtonColors();
    }


    private void UpdateToolButtonColors()
    {
        if (tool2DButton != null)
        {
            tool2DButton.SetBaseColor(
                SelectedTool == CutoutTool.TwoD
                    ? selectedToolColor
                    : unselectedToolColor
            );
        }

        if (tool3DButton != null)
        {
            tool3DButton.SetBaseColor(
                SelectedTool == CutoutTool.ThreeD
                    ? selectedToolColor
                    : unselectedToolColor
            );
        }

        if (trackingButton != null)
        {
            trackingButton.SetBaseColor(
                SelectedTool == CutoutTool.Tracking
                    ? selectedToolColor
                    : unselectedToolColor
            );
        }
    }
}
