
using UnityEngine;

[DisallowMultipleComponent]
public class CutoutEditMenu : MonoBehaviour
{
    [Header("Scene References")]
    [SerializeField]
    private CutoutSelectionManager selectionManager;

    [SerializeField]
    private CutoutResizeController resizeController;

    [Header("Menu References")]
    [SerializeField] private GameObject menuContent;
    [SerializeField] private VRMenuButton deleteButton;
    [SerializeField] private VRMenuButton resizeButton;

    [Header("Position Settings")]
    [SerializeField] private float sideGap = 0.03f;
    [SerializeField] private float surfaceOffset = 0.03f;

    private SelectableCutout currentCutout;
    private RectTransform menuRect;

    private void Awake()
    {
        menuRect = GetComponent<RectTransform>();

        if (menuContent != null)
            menuContent.SetActive(false);
    }

    private void Start()
    {

        if (resizeController == null)
        {
            resizeController =
                FindFirstObjectByType<CutoutResizeController>();
        }


        if (selectionManager == null)
        {
            selectionManager =
                FindFirstObjectByType<CutoutSelectionManager>();
        }

        if (selectionManager == null)
        {
            Debug.LogWarning(
                "CutoutEditMenu: Selection Manager not found."
            );

            return;
        }

        selectionManager.OnSelectionChanged +=
            HandleSelectionChanged;

        if (deleteButton != null)
            deleteButton.onClick.AddListener(DeleteSelectedCutout);

        if (resizeButton != null)
            resizeButton.onClick.AddListener(BeginResize);

        HandleSelectionChanged(
            selectionManager.SelectedCutout
        );
    }

    private void OnDestroy()
    {
        if (selectionManager != null)
        {
            selectionManager.OnSelectionChanged -=
                HandleSelectionChanged;
        }

        if (deleteButton != null)
            deleteButton.onClick.RemoveListener(
                DeleteSelectedCutout
            );

        if (resizeButton != null)
            resizeButton.onClick.RemoveListener(
                BeginResize
            );
    }


    private void HandleSelectionChanged(
        SelectableCutout cutout)
    {
        if (resizeController != null)
            resizeController.EndResize();

        currentCutout = cutout;

        if (currentCutout == null)
        {
            HideMenu();
            return;
        }

        UpdateMenuPosition();
        ShowMenu();
    }


    private void LateUpdate()
    {
        if (currentCutout == null)
        {
            if (menuContent != null &&
                menuContent.activeSelf)
            {
                HideMenu();
            }

            return;
        }

        if (menuContent != null &&
            menuContent.activeSelf)
        {
            UpdateMenuPosition();
        }
    }


    private void UpdateMenuPosition()
    {
        if (currentCutout == null || menuRect == null)
            return;

        Transform cutout = currentCutout.transform;

        if (currentCutout.VolumeTool)
        {
            PoARtal.Cutouts.VolumeEditMenu.Place(menuRect, cutout, Camera.main?.transform, sideGap, surfaceOffset);
            return;
        }

        Vector3 right = cutout.right;
        Vector3 up = cutout.up;
        Vector3 origin = cutout.position;

        float menuHalfWidth =
            menuRect.rect.width *
            Mathf.Abs(transform.lossyScale.x) * 0.5f;

        float menuHalfHeight =
            menuRect.rect.height *
            Mathf.Abs(transform.lossyScale.y) * 0.5f;

        float cutoutHalfWidth =
            Mathf.Abs(cutout.lossyScale.x) * 0.5f;

        float rightPosition =
            cutoutHalfWidth + sideGap + menuHalfWidth;

        float leftPosition =
            -cutoutHalfWidth - sideGap - menuHalfWidth;

        float targetX = rightPosition;
        float targetY = 0f;

        Collider surface = currentCutout.SurfaceCollider;

        if (surface != null)
        {
            float minX = float.PositiveInfinity;
            float maxX = float.NegativeInfinity;
            float minY = float.PositiveInfinity;
            float maxY = float.NegativeInfinity;

            Bounds bounds = surface.bounds;
            BoxCollider box = surface as BoxCollider;

            // Calculate the surface limits.
            for (int x = -1; x <= 1; x += 2)
            {
                for (int y = -1; y <= 1; y += 2)
                {
                    for (int z = -1; z <= 1; z += 2)
                    {
                        Vector3 sign = new Vector3(x, y, z);

                        Vector3 point;

                        if (box != null)
                        {
                            Vector3 localPoint =
                                box.center +
                                Vector3.Scale(
                                    box.size * 0.5f,
                                    sign
                                );

                            point = box.transform.TransformPoint(
                                localPoint
                            );
                        }
                        else
                        {
                            point = bounds.center +
                                Vector3.Scale(
                                    bounds.extents,
                                    sign
                                );
                        }

                        Vector3 relative = point - origin;

                        float px = Vector3.Dot(relative, right);
                        float py = Vector3.Dot(relative, up);

                        minX = Mathf.Min(minX, px);
                        maxX = Mathf.Max(maxX, px);
                        minY = Mathf.Min(minY, py);
                        maxY = Mathf.Max(maxY, py);
                    }
                }
            }

            const float edgePadding = 0.02f;

            float safeMinX =
                minX + menuHalfWidth + edgePadding;

            float safeMaxX =
                maxX - menuHalfWidth - edgePadding;

            float safeMinY =
                minY + menuHalfHeight + edgePadding;

            float safeMaxY =
                maxY - menuHalfHeight - edgePadding;

            // Prefer the right side.
            if (safeMinX <= safeMaxX)
            {
                if (rightPosition >= safeMinX &&
                    rightPosition <= safeMaxX)
                {
                    targetX = rightPosition;
                }
                // Try the left side.
                else if (leftPosition >= safeMinX &&
                         leftPosition <= safeMaxX)
                {
                    targetX = leftPosition;
                }
                // Fall back to an accessible position.
                else
                {
                    targetX = Mathf.Clamp(
                        0f,
                        safeMinX,
                        safeMaxX
                    );
                }
            }
            else
            {
                targetX = (minX + maxX) * 0.5f;
            }

            // Keep the menu inside vertical wall limits.
            if (safeMinY <= safeMaxY)
            {
                targetY = Mathf.Clamp(
                    0f,
                    safeMinY,
                    safeMaxY
                );
            }
            else
            {
                targetY = (minY + maxY) * 0.5f;
            }
        }

        Vector3 targetPosition =
            origin
            + right * targetX
            + up * targetY
            - cutout.forward * surfaceOffset;

        transform.SetPositionAndRotation(
            targetPosition,
            cutout.rotation
        );
    }


    private void ShowMenu()
    {
        if (menuContent == null)
            return;

        menuContent.SetActive(true);

        Canvas.ForceUpdateCanvases();

        if (deleteButton != null)
            deleteButton.FitColliderToRect();

        if (resizeButton != null)
            resizeButton.FitColliderToRect();
    }

    private void HideMenu()
    {
        if (menuContent != null)
            menuContent.SetActive(false);
    }

    public void DeleteSelectedCutout()
    {
        if (currentCutout == null)
            return;

        SelectableCutout cutoutToDelete = currentCutout;

        if (selectionManager != null)
            selectionManager.ClearSelection();

        HideMenu();

        cutoutToDelete.gameObject.SetActive(false);

        Destroy(cutoutToDelete.gameObject);
    }


    public void BeginResize()
    {
        if (currentCutout == null)
            return;

        if (resizeController == null)
        {
            Debug.LogWarning(
                "Resize Controller not found."
            );

            return;
        }

        if (resizeController.BeginResize(currentCutout))
        {
            HideMenu();
        }
    }

}
