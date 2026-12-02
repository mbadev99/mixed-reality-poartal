using UnityEngine;
using UnityEngine.InputSystem;

[RequireComponent(typeof(LineRenderer))]
public class PortalSpawner : MonoBehaviour
{
    [Header("Portal Settings")]
    [SerializeField] private GameObject portalPrefab;
    [SerializeField] private LayerMask wallLayer = ~0;
    [SerializeField] private float maxRayDistance = 10f;
    [SerializeField] private float surfaceOffset = 0.01f;

    [Header("Controller Input")]
    [SerializeField] private InputActionReference triggerAction;

    private LineRenderer laserLine;
    private RaycastHit currentHit;
    private bool isHittingWall;

    private void Awake()
    {
        laserLine = GetComponent<LineRenderer>();
        laserLine.positionCount = 2;
        laserLine.useWorldSpace = true;
    }

    private void OnEnable()
    {
        if (triggerAction != null && triggerAction.action != null)
        {
            triggerAction.action.Enable();
            triggerAction.action.performed += OnTriggerPressed;
        }
    }

    private void OnDisable()
    {
        if (triggerAction != null && triggerAction.action != null)
        {
            triggerAction.action.performed -= OnTriggerPressed;
        }
    }

    private void Update()
    {
        Vector3 startPos = transform.position;
        Vector3 direction = transform.forward;

        laserLine.SetPosition(0, startPos);

        if (Physics.Raycast(startPos, direction, out currentHit, maxRayDistance, wallLayer))
        {
            isHittingWall = true;
            laserLine.SetPosition(1, currentHit.point);
        }
        else
        {
            isHittingWall = false;
            laserLine.SetPosition(1, startPos + direction * maxRayDistance);
        }
    }

    private void OnTriggerPressed(InputAction.CallbackContext context)
    {
        if (!isHittingWall || portalPrefab == null)
            return;

        // ۱ سانتی‌متر جلوتر از سطح دیوار برای جلوگیری از چشمک‌زدن (Z-Fighting)
        Vector3 spawnPos = currentHit.point + currentHit.normal * surfaceOffset;

        // چرخاندن روی اصلی Quad دقیقاً روبه‌روی سطح دیوار
        Vector3 upDir = Mathf.Abs(Vector3.Dot(currentHit.normal, Vector3.up)) > 0.99f
            ? transform.forward
            : Vector3.up;

        Quaternion spawnRot = Quaternion.LookRotation(-currentHit.normal, upDir);

        Instantiate(portalPrefab, spawnPos, spawnRot);
    }
}