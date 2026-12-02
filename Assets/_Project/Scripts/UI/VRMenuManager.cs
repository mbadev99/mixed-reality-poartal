using TMPro;
using UnityEngine;

public class VRMenuManager : MonoBehaviour
{
    [Header("Scene References")]
    [SerializeField] private BoundaryRoomBuilder roomBuilder;
    [SerializeField] private PortalDrawer portalDrawer;

    [Header("Transparency Toggle Button")]
    [SerializeField] private VRMenuButton modeButton;
    [SerializeField] private TMP_Text modeButtonLabel;
    [SerializeField] private Color normalModeButtonColor = new Color(0.16f, 0.45f, 0.85f, 0.95f);
    [SerializeField] private Color transparentModeButtonColor = new Color(0.15f, 0.65f, 0.45f, 0.95f);

    [Header("Portals Behavior")]
    [Tooltip("اگر روشن باشد، در حالت شفاف شدن کل اتاق، پورتال‌ها موقتاً مخفی می‌شوند و در برگشت ظاهر می‌شوند")]
    [SerializeField] private bool hidePortalsWhenTransparent = true;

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

    private void Start()
    {
        if (roomBuilder == null)
            roomBuilder = FindFirstObjectByType<BoundaryRoomBuilder>();

        if (portalDrawer == null)
            portalDrawer = FindFirstObjectByType<PortalDrawer>();

        if (Camera.main != null)
            headTransform = Camera.main.transform;

        ApplyMode();
    }

    private void LateUpdate()
    {
        if (!followUser || headTransform == null)
            return;

        Vector3 flatForward = Vector3.ProjectOnPlane(headTransform.forward, Vector3.up).normalized;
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

        Vector3 dirToMenu = Vector3.ProjectOnPlane(transform.position - headTransform.position, Vector3.up).normalized;
        float angle = Vector3.Angle(flatForward, dirToMenu);

        if (angle > followAngleThreshold)
            UpdateTargetTransform(flatForward);

        transform.position = Vector3.Lerp(transform.position, targetPosition, Time.deltaTime * followSpeed);
        transform.rotation = Quaternion.Slerp(transform.rotation, targetRotation, Time.deltaTime * followSpeed);
    }

    private void UpdateTargetTransform(Vector3 flatForward)
    {
        targetPosition = headTransform.position + flatForward * distanceFromHead + Vector3.up * heightOffset;
        Vector3 lookDir = (targetPosition - headTransform.position).normalized;
        targetRotation = Quaternion.LookRotation(lookDir, Vector3.up);
    }

    public void ToggleTransparencyMode()
    {
        isTransparentMode = !isTransparentMode;
        ApplyMode();
    }

    private void ApplyMode()
    {
        if (roomBuilder != null)
            roomBuilder.SetRoomTransparent(isTransparentMode);

        if (portalDrawer != null && hidePortalsWhenTransparent)
        {
            portalDrawer.SetPortalsVisible(!isTransparentMode);
            portalDrawer.SetDrawingEnabled(!isTransparentMode);
        }

        if (modeButtonLabel != null)
            modeButtonLabel.text = isTransparentMode ? "Normal VR" : "Transparent";

        if (modeButton != null)
            modeButton.SetBaseColor(isTransparentMode ? transparentModeButtonColor : normalModeButtonColor);
    }
}