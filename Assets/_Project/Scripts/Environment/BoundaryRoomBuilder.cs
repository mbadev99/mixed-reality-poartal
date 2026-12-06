using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using Unity.XR.CoreUtils;
using TMPro;

public class BoundaryRoomBuilder : MonoBehaviour
{
    [Header("Room Materials")]
    [SerializeField] private Material wallMaterial;
    [SerializeField] private Material floorMaterial;
    [SerializeField] private Material ceilingMaterial;

    [Header("Room Dimensions & Fit")]
    [SerializeField] private float wallHeight = 2.6f;
    [SerializeField] private float wallThickness = 0.08f;
    [Range(0f, 0.2f)]
    [SerializeField] private float inwardMargin = 0.015f; // Linear inward offset (meters) inside physical walls
    [SerializeField] private Vector2 fallbackSize = new Vector2(3.5f, 3.5f);

    [Header("Floor Ball, Plumb Line & Gizmo Calibration")]
    [SerializeField] private bool calibrateOnStartup = true;
    [SerializeField] private Transform rightControllerTransform; // Auto-detected if left empty
    [SerializeField] private float cursorBallRadius = 0.045f;
    [SerializeField] private float heightAdjustSpeed = 1.4f; // Vertical ball speed (m/s) via right thumbstick
    [SerializeField] private float maxFloorReachDistance = 10f;
    [SerializeField] private Color borderGuideColor = new Color(0.1f, 0.95f, 0.35f, 0.95f);
    [SerializeField] private Color handleIdleColor = new Color(0.15f, 0.75f, 1.0f, 0.9f);
    [SerializeField] private Color handleHoverColor = new Color(1.0f, 0.85f, 0.1f, 1.0f);
    [SerializeField] private Color handleActiveColor = new Color(0.1f, 1.0f, 0.35f, 1.0f);

    [Header("Transparency Settings")]
    [SerializeField] private Material roomTransparentTemplate;
    [Range(0.05f, 0.95f)]
    [SerializeField] private float transparentAlpha = 0.25f;
    [SerializeField] private float fadeDuration = 0.25f;
    [SerializeField] private List<Renderer> extraVRRenderers = new List<Renderer>();

    public bool IsCalibrating { get; private set; }

    private enum CalibrationStage
    {
        None,
        Corner1,
        Corner2,
        OppositeWall,
        AdjustAndConfirm
    }

    private enum WallSide
    {
        North = 0, // +Z
        South = 1, // -Z
        East = 2,  // +X
        West = 3   // -X
    }

    private CalibrationStage currentStage = CalibrationStage.None;
    private readonly List<Vector2> sampledFloorPointsXZ = new List<Vector2>(3);
    private readonly List<GameObject> cornerMarkers = new List<GameObject>();

    // 2D Floor Cursor + Vertical Plumb Line + Single Calibrated Pointer Ray
    private GameObject floorCursorRoot;
    private Transform cursorBallTf;
    private LineRenderer calibrationPointerRay;
    private LineRenderer livePreviewLine;
    private LineRenderer livePreviewRect;
    private Vector2 currentCursorXZ;
    private float cursorHeightOffset;
    private bool cursorInitialized;

    // Current calibrated room state in tracking space
    private Vector2 currentCenterXZ;
    private float currentFloorY;
    private float currentYawDegrees;
    private float currentWidth;
    private float currentDepth;

    // Cached room surface transforms
    private GameObject roomRoot;
    private Transform floorTf;
    private Transform ceilingTf;
    private Transform wallNorthTf;
    private Transform wallSouthTf;
    private Transform wallEastTf;
    private Transform wallWestTf;
    private Light roomPointLight;

    // Interactive Gizmo wall handles & wireframe preview
    private GameObject gizmoRoot;
    private readonly Transform[] wallHandles = new Transform[4];
    private readonly Collider[] wallHandleColliders = new Collider[4];
    private readonly Material[] wallHandleMaterials = new Material[4];
    private readonly LineRenderer[] borderLines = new LineRenderer[12];

    // Dragging state (world-space aligned)
    private int hoveredHandleIndex = -1;
    private int grabbedHandleIndex = -1;
    private Vector3 grabStartControllerWorldPos;
    private Vector3 grabWallOutwardWorldNormal;
    private Vector2 grabStartCenterXZ;
    private float grabStartWidth;
    private float grabStartDepth;

    // Floating UI prompt
    private GameObject promptRoot;
    private TextMeshProUGUI promptText;
    private Collider confirmButtonCollider;
    private Image confirmButtonImage;

    private Transform trackingOrigin;
    private Transform headTransform;
    private bool isTransparent;
    private Coroutine fadeCoroutine;

    private bool prevTriggerPressed;
    private bool prevConfirmBtnPressed;
    private bool prevRetryBtnPressed;

    private readonly List<Renderer> roomRenderers = new List<Renderer>();
    private readonly Dictionary<Renderer, Material[]> opaqueMaterialsMap = new Dictionary<Renderer, Material[]>();
    private readonly Dictionary<Renderer, Material[]> transparentMaterialsMap = new Dictionary<Renderer, Material[]>();

    private void Start()
    {
        XROrigin xrOrigin = FindFirstObjectByType<XROrigin>();
        if (xrOrigin != null)
        {
            trackingOrigin = xrOrigin.CameraFloorOffsetObject != null
                ? xrOrigin.CameraFloorOffsetObject.transform
                : xrOrigin.transform;
        }
        else
        {
            trackingOrigin = transform;
        }

        if (Camera.main != null)
            headTransform = Camera.main.transform;

        if (rightControllerTransform == null)
            rightControllerTransform = FindRightControllerTransform(xrOrigin);

        currentCenterXZ = Vector2.zero;
        currentFloorY = 0f;
        currentYawDegrees = 0f;
        currentWidth = Mathf.Max(1.2f, fallbackSize.x - 2f * inwardMargin);
        currentDepth = Mathf.Max(1.2f, fallbackSize.y - 2f * inwardMargin);

        EnsureRoomHierarchyBuilt();
        UpdateRoomGeometry();

        if (calibrateOnStartup)
        {
            StartCornerCalibration();
        }
    }

    private void Update()
    {
        if (!IsCalibrating) return;

        UpdatePromptTransform();
        HandleCalibrationUpdate();
    }

    private void OnDestroy()
    {
        CleanupCornerMarkers();
        if (floorCursorRoot != null) Destroy(floorCursorRoot);
        if (calibrationPointerRay != null) Destroy(calibrationPointerRay.gameObject);
        if (gizmoRoot != null) Destroy(gizmoRoot);
        if (promptRoot != null) Destroy(promptRoot);
        if (roomRoot != null) Destroy(roomRoot);
    }

    /// <summary>
    /// Hides the virtual room while sampling corners, then reveals it in semi-transparent mode for wall fine-tuning.
    /// </summary>
    public void StartCornerCalibration()
    {
        if (rightControllerTransform == null)
            rightControllerTransform = FindRightControllerTransform(FindFirstObjectByType<XROrigin>());

        IsCalibrating = true;
        hoveredHandleIndex = -1;
        grabbedHandleIndex = -1;
        cursorInitialized = false;
        cursorHeightOffset = 0f;
        sampledFloorPointsXZ.Clear();
        CleanupCornerMarkers();

        if (gizmoRoot != null)
            gizmoRoot.SetActive(false);

        SetRoomVisible(false);
        SetRoomCollidersEnabled(false);

        EnsureFloorCursorBuilt();
        SetFloorCursorActive(true);
        SetCalibrationRayActive(true);

        CreateOrShowPrompt();
        SetStage(CalibrationStage.Corner1);
    }

    private void SetStage(CalibrationStage stage)
    {
        currentStage = stage;
        if (confirmButtonCollider != null)
            confirmButtonCollider.gameObject.SetActive(stage == CalibrationStage.AdjustAndConfirm);

        if (livePreviewLine != null)
            livePreviewLine.gameObject.SetActive(stage == CalibrationStage.Corner2);

        if (livePreviewRect != null)
            livePreviewRect.gameObject.SetActive(stage == CalibrationStage.OppositeWall);

        if (promptText == null) return;

        switch (stage)
        {
            case CalibrationStage.Corner1:
                promptText.text =
                    "<b>STEP 1 / 4 : CORNER 1</b>\n" +
                    "Align the <b>Vertical Green Line</b> with the <b>first wall corner</b> (use Right Thumbstick Up/Down to raise ball above furniture)\n" +
                    "and press <b>Trigger</b>.";
                break;

            case CalibrationStage.Corner2:
                promptText.text =
                    "<b>STEP 2 / 4 : CORNER 2</b>\n" +
                    "Align the <b>Vertical Green Line</b> with the <b>second corner on the same wall</b>\n" +
                    "and press <b>Trigger</b>.";
                break;

            case CalibrationStage.OppositeWall:
                promptText.text =
                    "<b>STEP 3 / 4 : OPPOSITE WALL</b>\n" +
                    "Move the <b>Vertical Green Line</b> across to the <b>opposite wall</b>\n" +
                    "and press <b>Trigger</b>.";
                break;

            case CalibrationStage.AdjustAndConfirm:
                promptText.text =
                    "<b>STEP 4 / 4 : FINE-TUNE WALLS & CONFIRM</b>\n" +
                    "Point at any <b>Blue Wall Handle</b> and hold <b>Trigger</b> to push/pull that wall.\n" +
                    "Press <b>A</b> (or click <b>CONFIRM</b>) when aligned  |  Press <b>B / Grip</b> to Restart";
                break;
        }
    }

    private void HandleCalibrationUpdate()
    {
        InputDevice rightHand = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);

        bool triggerPressed = false;
        if (rightHand.isValid)
        {
            if (rightHand.TryGetFeatureValue(CommonUsages.triggerButton, out bool trigBtn) && trigBtn)
                triggerPressed = true;
            else if (rightHand.TryGetFeatureValue(CommonUsages.trigger, out float trigVal) && trigVal > 0.75f)
                triggerPressed = true;
        }

        bool confirmBtnPressed = rightHand.isValid &&
            rightHand.TryGetFeatureValue(CommonUsages.primaryButton, out bool priBtn) && priBtn;

        bool retryBtnPressed = rightHand.isValid &&
            ((rightHand.TryGetFeatureValue(CommonUsages.gripButton, out bool gripBtn) && gripBtn) ||
             (rightHand.TryGetFeatureValue(CommonUsages.secondaryButton, out bool secBtn) && secBtn));

        bool triggerDown = triggerPressed && !prevTriggerPressed;
        bool triggerUp = !triggerPressed && prevTriggerPressed;
        bool confirmDown = confirmBtnPressed && !prevConfirmBtnPressed;
        bool retryDown = retryBtnPressed && !prevRetryBtnPressed;

        prevTriggerPressed = triggerPressed;
        prevConfirmBtnPressed = confirmBtnPressed;
        prevRetryBtnPressed = retryBtnPressed;

        if (retryDown && currentStage != CalibrationStage.Corner1)
        {
            StartCornerCalibration();
            return;
        }

        if (!TryGetControllerWorldRay(rightHand, out Vector3 rayOriginWorld, out Vector3 rayDirWorld))
            return;

        if (currentStage == CalibrationStage.AdjustAndConfirm)
        {
            HandleGizmoWallAdjustment(rayOriginWorld, rayDirWorld, triggerPressed, triggerDown, triggerUp, confirmDown);
            return;
        }

        float thumbstickY = 0f;
        if (rightHand.isValid && rightHand.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick))
        {
            if (Mathf.Abs(stick.y) > 0.15f)
                thumbstickY = stick.y;
        }

        UpdateFloorCursorBall(rayOriginWorld, rayDirWorld, thumbstickY);

        if (!triggerDown || !cursorInitialized) return;

        if (sampledFloorPointsXZ.Count > 0 &&
            Vector2.Distance(sampledFloorPointsXZ[sampledFloorPointsXZ.Count - 1], currentCursorXZ) < 0.2f)
        {
            return;
        }

        sampledFloorPointsXZ.Add(currentCursorXZ);
        SpawnCornerMarker(currentCursorXZ, sampledFloorPointsXZ.Count);

        if (sampledFloorPointsXZ.Count == 1)
        {
            SetStage(CalibrationStage.Corner2);
        }
        else if (sampledFloorPointsXZ.Count == 2)
        {
            SpawnEdgeLine(sampledFloorPointsXZ[0], sampledFloorPointsXZ[1]);
            SetStage(CalibrationStage.OppositeWall);
        }
        else if (sampledFloorPointsXZ.Count >= 3)
        {
            ComputeRoomFromThreePointsXZ(sampledFloorPointsXZ[0], sampledFloorPointsXZ[1], sampledFloorPointsXZ[2]);
            UpdateRoomGeometry();

            SetFloorCursorActive(false);
            CleanupCornerMarkers();

            SetRoomVisible(true);
            isTransparent = true;
            ApplyTransparencyImmediate(true);
            SetTransparentAlpha(0.22f);

            EnsureGizmoBuilt();
            gizmoRoot.SetActive(true);
            UpdateGizmoGeometry();

            SetStage(CalibrationStage.AdjustAndConfirm);
        }
    }

    /// <summary>
    /// Reads the exact world-space pointer ray from the Right Controller Transform (matching PortalDrawer),
    /// falling back to XR InputDevice only if no controller Transform exists in the scene.
    /// </summary>
    private bool TryGetControllerWorldRay(InputDevice rightHand, out Vector3 originWorld, out Vector3 dirWorld)
    {
        if (rightControllerTransform != null)
        {
            originWorld = rightControllerTransform.position;
            dirWorld = rightControllerTransform.forward.normalized;
            return true;
        }

        if (rightHand.isValid && rightHand.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 devPos))
        {
            Quaternion devRot = Quaternion.identity;
            rightHand.TryGetFeatureValue(CommonUsages.deviceRotation, out devRot);
            originWorld = trackingOrigin.TransformPoint(devPos);
            dirWorld = ((trackingOrigin.rotation * devRot) * Vector3.forward).normalized;
            return true;
        }

        originWorld = Vector3.zero;
        dirWorld = Vector3.forward;
        return false;
    }

    private static Transform FindRightControllerTransform(XROrigin xrOrigin)
    {
        Transform searchRoot = xrOrigin != null ? xrOrigin.transform : null;
        Transform[] candidates = searchRoot != null
            ? searchRoot.GetComponentsInChildren<Transform>(true)
            : FindObjectsByType<Transform>(FindObjectsSortMode.None);

        Transform bestMatch = null;
        for (int i = 0; i < candidates.Length; i++)
        {
            Transform t = candidates[i];
            string lower = t.name.ToLowerInvariant();
            if (!lower.Contains("right")) continue;

            if (lower.Contains("controller") || lower.Contains("hand"))
            {
                // Prefer the transform that actually holds a tracked pose / controller component
                Component[] comps = t.GetComponents<Component>();
                for (int c = 0; c < comps.Length; c++)
                {
                    if (comps[c] == null) continue;
                    string typeName = comps[c].GetType().Name;
                    if (typeName.Contains("TrackedPoseDriver") ||
                        typeName.Contains("Controller") ||
                        typeName.Contains("Interactor"))
                    {
                        return t;
                    }
                }

                if (bestMatch == null)
                    bestMatch = t;
            }
        }

        return bestMatch;
    }

    private void UpdateFloorCursorBall(Vector3 rayOriginWorld, Vector3 rayDirWorld, float thumbstickY)
    {
        if (Mathf.Abs(thumbstickY) > 0f)
        {
            cursorHeightOffset = Mathf.Clamp(
                cursorHeightOffset + thumbstickY * heightAdjustSpeed * Time.deltaTime,
                0f,
                wallHeight);
        }

        float floorWorldY = trackingOrigin.TransformPoint(new Vector3(0f, currentFloorY, 0f)).y;
        Plane floorPlaneWorld = new Plane(Vector3.up, new Vector3(0f, floorWorldY, 0f));
        Ray worldRay = new Ray(rayOriginWorld, rayDirWorld);

        Vector3 hitWorld;
        if (rayDirWorld.y < -0.02f && floorPlaneWorld.Raycast(worldRay, out float enter))
        {
            hitWorld = worldRay.GetPoint(Mathf.Min(enter, maxFloorReachDistance));
        }
        else
        {
            Vector3 flatDir = Vector3.ProjectOnPlane(rayDirWorld, Vector3.up);
            if (flatDir.sqrMagnitude < 1e-4f)
                flatDir = Vector3.forward;
            else
                flatDir.Normalize();

            hitWorld = new Vector3(rayOriginWorld.x, floorWorldY, rayOriginWorld.z) + flatDir * maxFloorReachDistance;
        }

        Vector3 hitLocal = trackingOrigin.InverseTransformPoint(hitWorld);
        Vector2 targetXZ = new Vector2(hitLocal.x, hitLocal.z);

        if (!cursorInitialized)
        {
            currentCursorXZ = targetXZ;
            cursorInitialized = true;
        }
        else
        {
            currentCursorXZ = Vector2.Lerp(currentCursorXZ, targetXZ, Time.deltaTime * 28f);
        }

        floorCursorRoot.transform.localPosition = new Vector3(currentCursorXZ.x, currentFloorY, currentCursorXZ.y);

        float ballLocalY = cursorHeightOffset + cursorBallRadius;
        if (cursorBallTf != null)
            cursorBallTf.localPosition = new Vector3(0f, ballLocalY, 0f);

        Vector3 ballWorldPos = cursorBallTf != null
            ? cursorBallTf.position
            : trackingOrigin.TransformPoint(new Vector3(currentCursorXZ.x, currentFloorY + ballLocalY, currentCursorXZ.y));

        UpdateCalibrationRay(rayOriginWorld, ballWorldPos, true);

        if (currentStage == CalibrationStage.Corner2 && livePreviewLine != null && sampledFloorPointsXZ.Count >= 1)
        {
            Vector2 p1 = sampledFloorPointsXZ[0];
            livePreviewLine.SetPosition(0, new Vector3(p1.x, currentFloorY + 0.012f, p1.y));
            livePreviewLine.SetPosition(1, new Vector3(currentCursorXZ.x, currentFloorY + 0.012f, currentCursorXZ.y));
        }
        else if (currentStage == CalibrationStage.OppositeWall && livePreviewRect != null && sampledFloorPointsXZ.Count >= 2)
        {
            UpdateLiveFloorFootprintPreview(sampledFloorPointsXZ[0], sampledFloorPointsXZ[1], currentCursorXZ);
        }
    }

    private void UpdateLiveFloorFootprintPreview(Vector2 a, Vector2 b, Vector2 c)
    {
        Vector2 wall1Vec = b - a;
        float wall1Len = wall1Vec.magnitude;
        Vector2 dirU = wall1Len > 1e-4f ? (wall1Vec / wall1Len) : Vector2.right;
        Vector2 dirV = new Vector2(-dirU.y, dirU.x);
        float signedDepth = Vector2.Dot(c - a, dirV);

        Vector2 p0 = a;
        Vector2 p1 = b;
        Vector2 p2 = b + dirV * signedDepth;
        Vector2 p3 = a + dirV * signedDepth;
        float y = currentFloorY + 0.012f;

        livePreviewRect.SetPosition(0, new Vector3(p0.x, y, p0.y));
        livePreviewRect.SetPosition(1, new Vector3(p1.x, y, p1.y));
        livePreviewRect.SetPosition(2, new Vector3(p2.x, y, p2.y));
        livePreviewRect.SetPosition(3, new Vector3(p3.x, y, p3.y));
    }

    private void HandleGizmoWallAdjustment(
        Vector3 rayOriginWorld, Vector3 rayDirWorld, bool triggerPressed, bool triggerDown, bool triggerUp, bool confirmDown)
    {
        if (confirmDown)
        {
            ConfirmCalibration();
            return;
        }

        if (grabbedHandleIndex >= 0)
        {
            if (triggerUp || !triggerPressed)
            {
                grabbedHandleIndex = -1;
            }
            else
            {
                Vector3 deltaWorld = rayOriginWorld - grabStartControllerWorldPos;
                float signedPush = Vector3.Dot(deltaWorld, grabWallOutwardWorldNormal);

                ApplyWallDragDelta((WallSide)grabbedHandleIndex, signedPush);
                UpdateRoomGeometry();
                UpdateGizmoGeometry();
            }

            Vector3 handleWorldPos = wallHandles[grabbedHandleIndex >= 0 ? grabbedHandleIndex : 0].position;
            UpdateCalibrationRay(rayOriginWorld, handleWorldPos, true);
            UpdateHandleVisualColors();
            return;
        }

        hoveredHandleIndex = -1;
        bool hoveringConfirm = false;
        float closestDist = 8f;
        Vector3 hitWorldPoint = rayOriginWorld + rayDirWorld * 4f;

        RaycastHit[] hits = Physics.RaycastAll(rayOriginWorld, rayDirWorld, closestDist);
        for (int h = 0; h < hits.Length; h++)
        {
            RaycastHit hit = hits[h];
            if (hit.distance >= closestDist) continue;

            if (confirmButtonCollider != null && hit.collider == confirmButtonCollider)
            {
                hoveringConfirm = true;
                hoveredHandleIndex = -1;
                closestDist = hit.distance;
                hitWorldPoint = hit.point;
            }
            else
            {
                for (int i = 0; i < 4; i++)
                {
                    if (wallHandleColliders[i] != null && hit.collider == wallHandleColliders[i])
                    {
                        hoveredHandleIndex = i;
                        hoveringConfirm = false;
                        closestDist = hit.distance;
                        hitWorldPoint = hit.point;
                        break;
                    }
                }
            }
        }

        if (confirmButtonImage != null)
        {
            confirmButtonImage.color = hoveringConfirm
                ? new Color(0.15f, 0.95f, 0.45f, 1f)
                : new Color(0.1f, 0.72f, 0.35f, 1f);
        }

        if (triggerDown)
        {
            if (hoveringConfirm)
            {
                ConfirmCalibration();
                return;
            }

            if (hoveredHandleIndex >= 0)
            {
                grabbedHandleIndex = hoveredHandleIndex;
                grabStartControllerWorldPos = rayOriginWorld;
                grabStartCenterXZ = currentCenterXZ;
                grabStartWidth = currentWidth;
                grabStartDepth = currentDepth;
                grabWallOutwardWorldNormal = GetWallOutwardWorldNormal((WallSide)grabbedHandleIndex);
            }
        }

        UpdateCalibrationRay(rayOriginWorld, hitWorldPoint, hoveredHandleIndex >= 0 || hoveringConfirm);
        UpdateHandleVisualColors();
    }

    private Vector3 GetWallOutwardWorldNormal(WallSide side)
    {
        Vector3 localOutward = side switch
        {
            WallSide.North => Vector3.forward,
            WallSide.South => Vector3.back,
            WallSide.East => Vector3.right,
            _ => Vector3.left
        };
        return roomRoot.transform.TransformDirection(localOutward).normalized;
    }

    private void ApplyWallDragDelta(WallSide side, float signedPush)
    {
        const float minRoomSpan = 1.0f;
        Quaternion yawRot = Quaternion.Euler(0f, currentYawDegrees, 0f);

        if (side == WallSide.North || side == WallSide.South)
        {
            float newDepth = Mathf.Max(minRoomSpan, grabStartDepth + signedPush);
            float actualDelta = newDepth - grabStartDepth;
            float sign = (side == WallSide.North) ? 1f : -1f;

            Vector3 shift3D = yawRot * (Vector3.forward * (0.5f * actualDelta * sign));
            currentDepth = newDepth;
            currentCenterXZ = grabStartCenterXZ + new Vector2(shift3D.x, shift3D.z);
        }
        else
        {
            float newWidth = Mathf.Max(minRoomSpan, grabStartWidth + signedPush);
            float actualDelta = newWidth - grabStartWidth;
            float sign = (side == WallSide.East) ? 1f : -1f;

            Vector3 shift3D = yawRot * (Vector3.right * (0.5f * actualDelta * sign));
            currentWidth = newWidth;
            currentCenterXZ = grabStartCenterXZ + new Vector2(shift3D.x, shift3D.z);
        }
    }

    private void ConfirmCalibration()
    {
        IsCalibrating = false;
        currentStage = CalibrationStage.None;
        hoveredHandleIndex = -1;
        grabbedHandleIndex = -1;

        SetFloorCursorActive(false);
        SetCalibrationRayActive(false);
        CleanupCornerMarkers();

        if (gizmoRoot != null)
            gizmoRoot.SetActive(false);

        if (promptRoot != null)
            promptRoot.SetActive(false);

        SetRoomVisible(true);
        SetRoomCollidersEnabled(true);

        isTransparent = false;
        ApplyTransparencyImmediate(false);
    }

    private void SetRoomVisible(bool visible)
    {
        if (roomRoot != null)
            roomRoot.SetActive(visible);

        if (extraVRRenderers != null)
        {
            for (int i = 0; i < extraVRRenderers.Count; i++)
            {
                if (extraVRRenderers[i] != null)
                    extraVRRenderers[i].enabled = visible;
            }
        }
    }

    private void SetRoomCollidersEnabled(bool enabled)
    {
        if (roomRoot == null) return;
        Collider[] cols = roomRoot.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            if (gizmoRoot != null && cols[i].transform.IsChildOf(gizmoRoot.transform))
                continue;

            cols[i].enabled = enabled;
        }
    }

    private void ComputeRoomFromThreePointsXZ(Vector2 a, Vector2 b, Vector2 c)
    {
        Vector2 wall1Vec = b - a;
        float wall1Len = wall1Vec.magnitude;
        Vector2 dirU = wall1Len > 1e-4f ? (wall1Vec / wall1Len) : Vector2.right;

        Vector2 dirV = new Vector2(-dirU.y, dirU.x);
        float signedDepth = Vector2.Dot(c - a, dirV);
        if (signedDepth < 0f)
        {
            dirV = -dirV;
            signedDepth = -signedDepth;
        }

        currentCenterXZ = a + dirU * (wall1Len * 0.5f) + dirV * (signedDepth * 0.5f);
        float theta = Mathf.Atan2(dirU.y, dirU.x);
        currentYawDegrees = -theta * Mathf.Rad2Deg;

        currentWidth = Mathf.Max(1.2f, wall1Len - 2f * inwardMargin);
        currentDepth = Mathf.Max(1.2f, signedDepth - 2f * inwardMargin);
    }

    private static Material CreateUnlitMaterial(Color color)
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Sprites/Default");

        if (shader == null) return null;

        Material mat = new Material(shader);
        mat.color = color;
        return mat;
    }

    private void EnsureFloorCursorBuilt()
    {
        if (floorCursorRoot == null)
        {
            Material guideMat = CreateUnlitMaterial(borderGuideColor);

            floorCursorRoot = new GameObject("FloorCursorGroup");
            floorCursorRoot.transform.SetParent(trackingOrigin, false);

            // 1. Movable height sphere
            GameObject ballObj = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            ballObj.name = "CursorBall";
            Destroy(ballObj.GetComponent<Collider>());
            ballObj.transform.SetParent(floorCursorRoot.transform, false);
            ballObj.transform.localScale = Vector3.one * (cursorBallRadius * 2f);
            if (guideMat != null)
                ballObj.GetComponent<Renderer>().sharedMaterial = guideMat;
            cursorBallTf = ballObj.transform;

            // 2. Ground contact ring pinned on the floor plane
            GameObject ringObj = new GameObject("FloorContactRing");
            ringObj.transform.SetParent(floorCursorRoot.transform, false);
            LineRenderer ringLr = ringObj.AddComponent<LineRenderer>();
            ringLr.useWorldSpace = false;
            ringLr.loop = true;
            const int ringSegments = 24;
            ringLr.positionCount = ringSegments;
            ringLr.startWidth = 0.008f;
            ringLr.endWidth = 0.008f;
            if (guideMat != null)
                ringLr.sharedMaterial = guideMat;

            float ringRadius = cursorBallRadius * 1.4f;
            for (int i = 0; i < ringSegments; i++)
            {
                float ang = (i / (float)ringSegments) * Mathf.PI * 2f;
                ringLr.SetPosition(i, new Vector3(Mathf.Cos(ang) * ringRadius, 0.008f, Mathf.Sin(ang) * ringRadius));
            }

            // 3. Vertical plumb line from floor to ceiling
            GameObject plumbObj = new GameObject("VerticalPlumbLine");
            plumbObj.transform.SetParent(floorCursorRoot.transform, false);
            LineRenderer plumbLr = plumbObj.AddComponent<LineRenderer>();
            plumbLr.useWorldSpace = false;
            plumbLr.positionCount = 2;
            plumbLr.startWidth = 0.01f;
            plumbLr.endWidth = 0.01f;
            plumbLr.SetPosition(0, Vector3.zero);
            plumbLr.SetPosition(1, new Vector3(0f, wallHeight, 0f));
            if (guideMat != null)
                plumbLr.sharedMaterial = guideMat;

            // 4. Live Wall 1 preview line (active during Step 2)
            GameObject lineObj = new GameObject("LiveWall1Preview");
            lineObj.transform.SetParent(trackingOrigin, false);
            livePreviewLine = lineObj.AddComponent<LineRenderer>();
            livePreviewLine.useWorldSpace = false;
            livePreviewLine.positionCount = 2;
            livePreviewLine.startWidth = 0.015f;
            livePreviewLine.endWidth = 0.015f;
            if (guideMat != null)
                livePreviewLine.sharedMaterial = guideMat;
            lineObj.SetActive(false);

            // 5. Live 4-wall floor rectangle preview (active during Step 3)
            GameObject rectObj = new GameObject("LiveRoomFootprintPreview");
            rectObj.transform.SetParent(trackingOrigin, false);
            livePreviewRect = rectObj.AddComponent<LineRenderer>();
            livePreviewRect.useWorldSpace = false;
            livePreviewRect.loop = true;
            livePreviewRect.positionCount = 4;
            livePreviewRect.startWidth = 0.015f;
            livePreviewRect.endWidth = 0.015f;
            if (guideMat != null)
                livePreviewRect.sharedMaterial = guideMat;
            rectObj.SetActive(false);
        }

        if (calibrationPointerRay == null)
        {
            GameObject rayObj = new GameObject("CalibrationPointerRay");
            calibrationPointerRay = rayObj.AddComponent<LineRenderer>();
            calibrationPointerRay.useWorldSpace = true;
            calibrationPointerRay.positionCount = 2;
            calibrationPointerRay.startWidth = 0.006f;
            calibrationPointerRay.endWidth = 0.004f;
            Material rayMat = CreateUnlitMaterial(handleIdleColor);
            if (rayMat != null)
                calibrationPointerRay.sharedMaterial = rayMat;
        }
    }

    private void SetFloorCursorActive(bool active)
    {
        if (floorCursorRoot != null) floorCursorRoot.SetActive(active);
        if (!active)
        {
            if (livePreviewLine != null) livePreviewLine.gameObject.SetActive(false);
            if (livePreviewRect != null) livePreviewRect.gameObject.SetActive(false);
        }
    }

    private void SetCalibrationRayActive(bool active)
    {
        if (calibrationPointerRay != null)
            calibrationPointerRay.gameObject.SetActive(active);
    }

    private void UpdateCalibrationRay(Vector3 originWorld, Vector3 endWorld, bool highlighted)
    {
        if (calibrationPointerRay == null) return;
        calibrationPointerRay.SetPosition(0, originWorld);
        calibrationPointerRay.SetPosition(1, endWorld);
        if (calibrationPointerRay.sharedMaterial != null)
        {
            calibrationPointerRay.sharedMaterial.color = highlighted ? handleHoverColor : handleIdleColor;
        }
    }

    private void EnsureRoomHierarchyBuilt()
    {
        if (roomRoot != null) return;

        roomRenderers.Clear();
        opaqueMaterialsMap.Clear();
        transparentMaterialsMap.Clear();

        roomRoot = new GameObject("VirtualRoom");
        roomRoot.transform.SetParent(trackingOrigin, false);

        floorTf = CreateSurface("Floor", floorMaterial).transform;
        ceilingTf = CreateSurface("Ceiling", ceilingMaterial).transform;
        wallNorthTf = CreateSurface("Wall_North", wallMaterial).transform;
        wallSouthTf = CreateSurface("Wall_South", wallMaterial).transform;
        wallEastTf = CreateSurface("Wall_East", wallMaterial).transform;
        wallWestTf = CreateSurface("Wall_West", wallMaterial).transform;

        GameObject lightObj = new GameObject("RoomLight");
        lightObj.transform.SetParent(roomRoot.transform, false);
        roomPointLight = lightObj.AddComponent<Light>();
        roomPointLight.type = LightType.Point;
        roomPointLight.intensity = 1.2f;

        RegisterExtraRenderers();
    }

    private void UpdateRoomGeometry()
    {
        if (roomRoot == null) return;

        roomRoot.transform.localPosition = new Vector3(currentCenterXZ.x, currentFloorY, currentCenterXZ.y);
        roomRoot.transform.localRotation = Quaternion.Euler(0f, currentYawDegrees, 0f);

        float halfW = currentWidth * 0.5f;
        float halfD = currentDepth * 0.5f;
        float halfH = wallHeight * 0.5f;

        floorTf.localPosition = new Vector3(0f, -0.025f, 0f);
        floorTf.localScale = new Vector3(currentWidth, 0.05f, currentDepth);

        ceilingTf.localPosition = new Vector3(0f, wallHeight + 0.025f, 0f);
        ceilingTf.localScale = new Vector3(currentWidth, 0.05f, currentDepth);

        float insetHalfW = halfW - wallThickness * 0.5f;
        float insetHalfD = halfD - wallThickness * 0.5f;

        wallNorthTf.localPosition = new Vector3(0f, halfH, insetHalfD);
        wallNorthTf.localScale = new Vector3(currentWidth, wallHeight, wallThickness);

        wallSouthTf.localPosition = new Vector3(0f, halfH, -insetHalfD);
        wallSouthTf.localScale = new Vector3(currentWidth, wallHeight, wallThickness);

        wallEastTf.localPosition = new Vector3(insetHalfW, halfH, 0f);
        wallEastTf.localScale = new Vector3(wallThickness, wallHeight, currentDepth);

        wallWestTf.localPosition = new Vector3(-insetHalfW, halfH, 0f);
        wallWestTf.localScale = new Vector3(wallThickness, wallHeight, currentDepth);

        if (roomPointLight != null)
        {
            roomPointLight.transform.localPosition = new Vector3(0f, wallHeight - 0.25f, 0f);
            roomPointLight.range = Mathf.Max(currentWidth, currentDepth) * 1.5f;
        }
    }

    private void EnsureGizmoBuilt()
    {
        if (gizmoRoot != null) return;

        gizmoRoot = new GameObject("RoomCalibrationGizmo");
        gizmoRoot.transform.SetParent(roomRoot.transform, false);

        Material borderMat = CreateUnlitMaterial(borderGuideColor);

        for (int i = 0; i < 12; i++)
        {
            GameObject lineObj = new GameObject($"BorderEdge_{i}");
            lineObj.transform.SetParent(gizmoRoot.transform, false);
            LineRenderer lr = lineObj.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.positionCount = 2;
            lr.startWidth = 0.015f;
            lr.endWidth = 0.015f;
            if (borderMat != null)
                lr.sharedMaterial = borderMat;
            borderLines[i] = lr;
        }

        string[] sideNames = { "Handle_North", "Handle_South", "Handle_East", "Handle_West" };
        for (int i = 0; i < 4; i++)
        {
            GameObject handleObj = GameObject.CreatePrimitive(PrimitiveType.Cube);
            handleObj.name = sideNames[i];
            handleObj.transform.SetParent(gizmoRoot.transform, false);
            handleObj.transform.localScale = new Vector3(0.32f, 0.20f, 0.06f);

            wallHandles[i] = handleObj.transform;
            wallHandleColliders[i] = handleObj.GetComponent<Collider>();

            Renderer r = handleObj.GetComponent<Renderer>();
            Material m = CreateUnlitMaterial(handleIdleColor);
            if (m != null)
            {
                r.sharedMaterial = m;
                wallHandleMaterials[i] = m;
            }
        }
    }

    private void UpdateGizmoGeometry()
    {
        if (gizmoRoot == null) return;

        float hw = currentWidth * 0.5f;
        float hd = currentDepth * 0.5f;
        float h = wallHeight;

        Vector3[] f =
        {
            new Vector3(-hw, 0.01f, -hd),
            new Vector3( hw, 0.01f, -hd),
            new Vector3( hw, 0.01f,  hd),
            new Vector3(-hw, 0.01f,  hd)
        };

        Vector3[] c =
        {
            new Vector3(-hw, h, -hd),
            new Vector3( hw, h, -hd),
            new Vector3( hw, h,  hd),
            new Vector3(-hw, h,  hd)
        };

        for (int i = 0; i < 4; i++)
        {
            int next = (i + 1) % 4;
            borderLines[i].SetPosition(0, f[i]);
            borderLines[i].SetPosition(1, f[next]);

            borderLines[i + 4].SetPosition(0, c[i]);
            borderLines[i + 4].SetPosition(1, c[next]);

            borderLines[i + 8].SetPosition(0, f[i]);
            borderLines[i + 8].SetPosition(1, c[i]);
        }

        float handleY = 1.2f;
        if (headTransform != null)
        {
            float localHeadY = roomRoot.transform.InverseTransformPoint(headTransform.position).y;
            handleY = Mathf.Clamp(localHeadY - 0.25f, 0.9f, 1.6f);
        }

        float innerOffsetW = hw - wallThickness - 0.03f;
        float innerOffsetD = hd - wallThickness - 0.03f;

        wallHandles[(int)WallSide.North].localPosition = new Vector3(0f, handleY, innerOffsetD);
        wallHandles[(int)WallSide.North].localRotation = Quaternion.identity;

        wallHandles[(int)WallSide.South].localPosition = new Vector3(0f, handleY, -innerOffsetD);
        wallHandles[(int)WallSide.South].localRotation = Quaternion.identity;

        wallHandles[(int)WallSide.East].localPosition = new Vector3(innerOffsetW, handleY, 0f);
        wallHandles[(int)WallSide.East].localRotation = Quaternion.Euler(0f, 90f, 0f);

        wallHandles[(int)WallSide.West].localPosition = new Vector3(-innerOffsetW, handleY, 0f);
        wallHandles[(int)WallSide.West].localRotation = Quaternion.Euler(0f, 90f, 0f);
    }

    private void UpdateHandleVisualColors()
    {
        for (int i = 0; i < 4; i++)
        {
            if (wallHandleMaterials[i] == null) continue;
            if (grabbedHandleIndex == i)
                wallHandleMaterials[i].color = handleActiveColor;
            else if (hoveredHandleIndex == i)
                wallHandleMaterials[i].color = handleHoverColor;
            else
                wallHandleMaterials[i].color = handleIdleColor;
        }
    }

    private void SpawnCornerMarker(Vector2 posXZ, int index)
    {
        GameObject markerRoot = new GameObject($"CalibCorner_{index}");
        markerRoot.transform.SetParent(trackingOrigin, false);
        markerRoot.transform.localPosition = new Vector3(posXZ.x, currentFloorY, posXZ.y);

        Material markerMat = CreateUnlitMaterial(borderGuideColor);

        GameObject sphere = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        Destroy(sphere.GetComponent<Collider>());
        sphere.transform.SetParent(markerRoot.transform, false);
        sphere.transform.localPosition = new Vector3(0f, 0.03f, 0f);
        sphere.transform.localScale = Vector3.one * 0.06f;
        if (markerMat != null)
            sphere.GetComponent<Renderer>().sharedMaterial = markerMat;

        LineRenderer lr = markerRoot.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.positionCount = 2;
        lr.startWidth = 0.012f;
        lr.endWidth = 0.012f;
        lr.SetPosition(0, Vector3.zero);
        lr.SetPosition(1, new Vector3(0f, wallHeight, 0f));
        if (markerMat != null)
            lr.sharedMaterial = markerMat;

        cornerMarkers.Add(markerRoot);
    }

    private void SpawnEdgeLine(Vector2 startXZ, Vector2 endXZ)
    {
        GameObject lineObj = new GameObject("CalibWall1Line");
        lineObj.transform.SetParent(trackingOrigin, false);

        LineRenderer lr = lineObj.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.positionCount = 2;
        lr.startWidth = 0.015f;
        lr.endWidth = 0.015f;
        lr.SetPosition(0, new Vector3(startXZ.x, currentFloorY + 0.012f, startXZ.y));
        lr.SetPosition(1, new Vector3(endXZ.x, currentFloorY + 0.012f, endXZ.y));

        Material m = CreateUnlitMaterial(borderGuideColor);
        if (m != null)
            lr.sharedMaterial = m;

        cornerMarkers.Add(lineObj);
    }

    private void CleanupCornerMarkers()
    {
        for (int i = 0; i < cornerMarkers.Count; i++)
        {
            if (cornerMarkers[i] != null)
                Destroy(cornerMarkers[i]);
        }
        cornerMarkers.Clear();
    }

    private void CreateOrShowPrompt()
    {
        if (promptRoot != null)
        {
            promptRoot.SetActive(true);
            return;
        }

        promptRoot = new GameObject("CalibrationPromptCanvas");
        Canvas canvas = promptRoot.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;

        RectTransform canvasRect = promptRoot.GetComponent<RectTransform>();
        canvasRect.sizeDelta = new Vector2(780f, 310f);
        promptRoot.transform.localScale = Vector3.one * 0.0011f;

        GameObject bgObj = new GameObject("Background");
        bgObj.transform.SetParent(promptRoot.transform, false);
        Image bgImg = bgObj.AddComponent<Image>();
        bgImg.color = new Color(0.08f, 0.1f, 0.14f, 0.9f);
        RectTransform bgRect = bgObj.GetComponent<RectTransform>();
        bgRect.anchorMin = Vector2.zero;
        bgRect.anchorMax = Vector2.one;
        bgRect.offsetMin = Vector2.zero;
        bgRect.offsetMax = Vector2.zero;

        GameObject textObj = new GameObject("InstructionText");
        textObj.transform.SetParent(promptRoot.transform, false);
        promptText = textObj.AddComponent<TextMeshProUGUI>();
        promptText.alignment = TextAlignmentOptions.Center;
        promptText.fontSize = 27f;
        promptText.color = Color.white;
        promptText.enableWordWrapping = true;

        RectTransform textRect = textObj.GetComponent<RectTransform>();
        textRect.anchorMin = new Vector2(0f, 0.28f);
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(26f, 10f);
        textRect.offsetMax = new Vector2(-26f, -16f);

        GameObject btnObj = new GameObject("ConfirmRoomButton");
        btnObj.transform.SetParent(promptRoot.transform, false);
        confirmButtonImage = btnObj.AddComponent<Image>();
        confirmButtonImage.color = new Color(0.1f, 0.72f, 0.35f, 1f);

        RectTransform btnRect = btnObj.GetComponent<RectTransform>();
        btnRect.anchorMin = new Vector2(0.3f, 0.06f);
        btnRect.anchorMax = new Vector2(0.7f, 0.25f);
        btnRect.offsetMin = Vector2.zero;
        btnRect.offsetMax = Vector2.zero;

        BoxCollider btnCol = btnObj.AddComponent<BoxCollider>();
        btnCol.size = new Vector3(312f, 59f, 12f);
        confirmButtonCollider = btnCol;

        GameObject btnLabelObj = new GameObject("Label");
        btnLabelObj.transform.SetParent(btnObj.transform, false);
        TextMeshProUGUI btnText = btnLabelObj.AddComponent<TextMeshProUGUI>();
        btnText.text = "CONFIRM ROOM";
        btnText.alignment = TextAlignmentOptions.Center;
        btnText.fontSize = 26f;
        btnText.fontStyle = FontStyles.Bold;
        btnText.color = Color.white;

        RectTransform lblRect = btnLabelObj.GetComponent<RectTransform>();
        lblRect.anchorMin = Vector2.zero;
        lblRect.anchorMax = Vector2.one;
        lblRect.offsetMin = Vector2.zero;
        lblRect.offsetMax = Vector2.zero;

        btnObj.SetActive(false);
    }

    private void UpdatePromptTransform()
    {
        if (promptRoot == null || headTransform == null) return;

        Vector3 flatForward = Vector3.ProjectOnPlane(headTransform.forward, Vector3.up);
        if (flatForward.sqrMagnitude < 1e-4f)
            flatForward = Vector3.forward;
        flatForward.Normalize();

        Vector3 targetPos = headTransform.position + flatForward * 1.3f + Vector3.down * 0.22f;
        promptRoot.transform.position = Vector3.Lerp(promptRoot.transform.position, targetPos, Time.deltaTime * 5f);
        promptRoot.transform.rotation = Quaternion.LookRotation(promptRoot.transform.position - headTransform.position);
    }

    private GameObject CreateSurface(string surfaceName, Material mat)
    {
        GameObject obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
        obj.name = surfaceName;
        obj.transform.SetParent(roomRoot.transform, false);

        Renderer rend = obj.GetComponent<Renderer>();
        if (mat != null)
            rend.sharedMaterial = mat;

        RegisterRenderer(rend);
        return obj;
    }

    private void RegisterExtraRenderers()
    {
        if (extraVRRenderers == null) return;
        foreach (Renderer r in extraVRRenderers)
        {
            if (r != null)
                RegisterRenderer(r);
        }
    }

    private void RegisterRenderer(Renderer rend)
    {
        if (rend == null || roomRenderers.Contains(rend)) return;

        roomRenderers.Add(rend);
        Material[] origMats = rend.sharedMaterials;
        opaqueMaterialsMap[rend] = origMats;

        if (roomTransparentTemplate != null)
        {
            Material[] transMats = new Material[origMats.Length];
            for (int i = 0; i < origMats.Length; i++)
            {
                Material clone = new Material(roomTransparentTemplate);
                if (origMats[i] != null && origMats[i].HasProperty("_BaseColor"))
                {
                    Color c = origMats[i].GetColor("_BaseColor");
                    c.a = transparentAlpha;
                    clone.SetColor("_BaseColor", c);
                }
                transMats[i] = clone;
            }
            transparentMaterialsMap[rend] = transMats;
        }
    }

    public void SetRoomTransparent(bool transparent)
    {
        if (IsCalibrating) return;

        isTransparent = transparent;
        if (fadeCoroutine != null)
            StopCoroutine(fadeCoroutine);

        fadeCoroutine = StartCoroutine(FadeRoomRoutine(transparent));
    }

    private IEnumerator FadeRoomRoutine(bool toTransparent)
    {
        if (toTransparent)
        {
            ApplyTransparencyImmediate(true);
            float t = 0f;
            while (t < fadeDuration)
            {
                t += Time.deltaTime;
                float alpha = Mathf.Lerp(1f, transparentAlpha, t / Mathf.Max(0.01f, fadeDuration));
                SetTransparentAlpha(alpha);
                yield return null;
            }
            SetTransparentAlpha(transparentAlpha);
        }
        else
        {
            float t = 0f;
            while (t < fadeDuration)
            {
                t += Time.deltaTime;
                float alpha = Mathf.Lerp(transparentAlpha, 1f, t / Mathf.Max(0.01f, fadeDuration));
                SetTransparentAlpha(alpha);
                yield return null;
            }
            ApplyTransparencyImmediate(false);
        }
    }

    private void ApplyTransparencyImmediate(bool transparent)
    {
        foreach (Renderer rend in roomRenderers)
        {
            if (rend == null) continue;
            if (transparent && transparentMaterialsMap.TryGetValue(rend, out Material[] transMats))
                rend.sharedMaterials = transMats;
            else if (!transparent && opaqueMaterialsMap.TryGetValue(rend, out Material[] origMats))
                rend.sharedMaterials = origMats;
        }
    }

    private void SetTransparentAlpha(float alpha)
    {
        foreach (var kvp in transparentMaterialsMap)
        {
            Material[] mats = kvp.Value;
            for (int i = 0; i < mats.Length; i++)
            {
                if (mats[i] != null && mats[i].HasProperty("_BaseColor"))
                {
                    Color c = mats[i].GetColor("_BaseColor");
                    c.a = alpha;
                    mats[i].SetColor("_BaseColor", c);
                }
            }
        }
    }
}