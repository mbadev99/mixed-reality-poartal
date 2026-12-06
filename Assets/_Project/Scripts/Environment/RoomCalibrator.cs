using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR;
using Unity.XR.CoreUtils;
using TMPro;

[Serializable]
public struct RoomCalibrationData
{
    public Vector2 centerXZ;
    public float floorY;
    public float yawDegrees;
    public float width;
    public float depth;
    public float wallHeight;
}

public class RoomCalibrator : MonoBehaviour
{
    [Header("Target Room Builder")]
    [SerializeField] private BoundaryRoomBuilder roomBuilder;

    [Header("Calibration Settings")]
    [SerializeField] private bool calibrateOnStartup = true;
    [SerializeField] private Transform rightControllerTransform; // Auto-detected if left empty
    [SerializeField] private float cursorBallRadius = 0.045f;
    [SerializeField] private float heightAdjustSpeed = 1.4f; // Vertical ball speed (m/s) via right thumbstick
    [SerializeField] private float maxFloorReachDistance = 10f;

    [Header("Visual Colors")]
    [SerializeField] private Color borderGuideColor = new Color(0.1f, 0.95f, 0.35f, 0.95f);
    [SerializeField] private Color handleIdleColor = new Color(0.15f, 0.75f, 1.0f, 0.9f);
    [SerializeField] private Color handleHoverColor = new Color(1.0f, 0.85f, 0.1f, 1.0f);
    [SerializeField] private Color handleActiveColor = new Color(0.1f, 1.0f, 0.35f, 1.0f);

    public bool IsCalibrating { get; private set; }
    public RoomCalibrationData CurrentData => currentData;

    public event Action<RoomCalibrationData> OnRoomUpdated;
    public event Action<RoomCalibrationData> OnCalibrationConfirmed;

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

    private RoomCalibrationData currentData;

    // Interactive Gizmo wall handles & wireframe preview
    private GameObject gizmoRoot;
    private readonly Transform[] wallHandles = new Transform[4];
    private readonly Collider[] wallHandleColliders = new Collider[4];
    private readonly Material[] wallHandleMaterials = new Material[4];
    private readonly LineRenderer[] borderLines = new LineRenderer[12];

    // Dragging state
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

    private bool prevTriggerPressed;
    private bool prevConfirmBtnPressed;
    private bool prevRetryBtnPressed;

    private void Awake()
    {
        if (roomBuilder == null)
            roomBuilder = GetComponent<BoundaryRoomBuilder>();
        if (roomBuilder == null)
            roomBuilder = FindFirstObjectByType<BoundaryRoomBuilder>();
    }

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

        currentData = roomBuilder != null
            ? roomBuilder.CreateDefaultData()
            : new RoomCalibrationData
            {
                centerXZ = Vector2.zero,
                floorY = 0f,
                yawDegrees = 0f,
                width = 3.5f,
                depth = 3.5f,
                wallHeight = 2.6f
            };

        if (roomBuilder != null)
        {
            roomBuilder.EnsureRoomHierarchyBuilt();
            roomBuilder.ApplyCalibration(currentData);
        }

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
    }

    /// <summary>
    /// Starts or restarts the 3-point corner sampling + 4-wall Gizmo adjustment workflow.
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

        if (roomBuilder != null)
        {
            roomBuilder.SetRoomVisible(false);
            roomBuilder.SetRoomCollidersEnabled(false, gizmoRoot != null ? gizmoRoot.transform : null);
        }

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

            SetFloorCursorActive(false);
            CleanupCornerMarkers();

            if (roomBuilder != null)
            {
                roomBuilder.ApplyCalibration(currentData);
                roomBuilder.SetRoomVisible(true);
                roomBuilder.SetCalibrationPreviewTransparency(true, 0.22f);
            }

            EnsureGizmoBuilt();
            if (gizmoRoot != null)
            {
                gizmoRoot.SetActive(true);
                UpdateGizmoGeometry();
            }

            OnRoomUpdated?.Invoke(currentData);
            SetStage(CalibrationStage.AdjustAndConfirm);
        }
    }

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
        float wallH = currentData.wallHeight > 0.5f ? currentData.wallHeight : 2.6f;

        if (Mathf.Abs(thumbstickY) > 0f)
        {
            cursorHeightOffset = Mathf.Clamp(
                cursorHeightOffset + thumbstickY * heightAdjustSpeed * Time.deltaTime,
                0f,
                wallH);
        }

        float floorWorldY = trackingOrigin.TransformPoint(new Vector3(0f, currentData.floorY, 0f)).y;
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

        floorCursorRoot.transform.localPosition = new Vector3(currentCursorXZ.x, currentData.floorY, currentCursorXZ.y);

        float ballLocalY = cursorHeightOffset + cursorBallRadius;
        if (cursorBallTf != null)
            cursorBallTf.localPosition = new Vector3(0f, ballLocalY, 0f);

        Vector3 ballWorldPos = cursorBallTf != null
            ? cursorBallTf.position
            : trackingOrigin.TransformPoint(new Vector3(currentCursorXZ.x, currentData.floorY + ballLocalY, currentCursorXZ.y));

        UpdateCalibrationRay(rayOriginWorld, ballWorldPos, true);

        if (currentStage == CalibrationStage.Corner2 && livePreviewLine != null && sampledFloorPointsXZ.Count >= 1)
        {
            Vector2 p1 = sampledFloorPointsXZ[0];
            livePreviewLine.SetPosition(0, new Vector3(p1.x, currentData.floorY + 0.012f, p1.y));
            livePreviewLine.SetPosition(1, new Vector3(currentCursorXZ.x, currentData.floorY + 0.012f, currentCursorXZ.y));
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
        float y = currentData.floorY + 0.012f;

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
                if (roomBuilder != null)
                    roomBuilder.ApplyCalibration(currentData);
                UpdateGizmoGeometry();
                OnRoomUpdated?.Invoke(currentData);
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
                grabStartCenterXZ = currentData.centerXZ;
                grabStartWidth = currentData.width;
                grabStartDepth = currentData.depth;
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

        Transform root = roomBuilder != null ? roomBuilder.RoomRoot : null;
        return root != null
            ? root.TransformDirection(localOutward).normalized
            : (Quaternion.Euler(0f, currentData.yawDegrees, 0f) * localOutward).normalized;
    }

    private void ApplyWallDragDelta(WallSide side, float signedPush)
    {
        const float minRoomSpan = 1.0f;
        Quaternion yawRot = Quaternion.Euler(0f, currentData.yawDegrees, 0f);

        if (side == WallSide.North || side == WallSide.South)
        {
            float newDepth = Mathf.Max(minRoomSpan, grabStartDepth + signedPush);
            float actualDelta = newDepth - grabStartDepth;
            float sign = (side == WallSide.North) ? 1f : -1f;

            Vector3 shift3D = yawRot * (Vector3.forward * (0.5f * actualDelta * sign));
            currentData.depth = newDepth;
            currentData.centerXZ = grabStartCenterXZ + new Vector2(shift3D.x, shift3D.z);
        }
        else
        {
            float newWidth = Mathf.Max(minRoomSpan, grabStartWidth + signedPush);
            float actualDelta = newWidth - grabStartWidth;
            float sign = (side == WallSide.East) ? 1f : -1f;

            Vector3 shift3D = yawRot * (Vector3.right * (0.5f * actualDelta * sign));
            currentData.width = newWidth;
            currentData.centerXZ = grabStartCenterXZ + new Vector2(shift3D.x, shift3D.z);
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

        if (roomBuilder != null)
        {
            roomBuilder.ApplyCalibration(currentData);
            roomBuilder.SetRoomVisible(true);
            roomBuilder.SetRoomCollidersEnabled(true);
            roomBuilder.SetCalibrationPreviewTransparency(false);
        }

        OnCalibrationConfirmed?.Invoke(currentData);
    }

    private void ComputeRoomFromThreePointsXZ(Vector2 a, Vector2 b, Vector2 c)
    {
        float margin = roomBuilder != null ? roomBuilder.InwardMargin : 0.015f;
        float wallH = roomBuilder != null ? roomBuilder.WallHeight : 2.6f;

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

        currentData.centerXZ = a + dirU * (wall1Len * 0.5f) + dirV * (signedDepth * 0.5f);
        float theta = Mathf.Atan2(dirU.y, dirU.x);
        currentData.yawDegrees = -theta * Mathf.Rad2Deg;
        currentData.width = Mathf.Max(1.2f, wall1Len - 2f * margin);
        currentData.depth = Mathf.Max(1.2f, signedDepth - 2f * margin);
        currentData.wallHeight = wallH;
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
        float wallH = currentData.wallHeight > 0.5f ? currentData.wallHeight : 2.6f;

        if (floorCursorRoot == null)
        {
            Material guideMat = CreateUnlitMaterial(borderGuideColor);

            floorCursorRoot = new GameObject("FloorCursorGroup");
            floorCursorRoot.transform.SetParent(trackingOrigin, false);

            GameObject ballObj = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            ballObj.name = "CursorBall";
            Destroy(ballObj.GetComponent<Collider>());
            ballObj.transform.SetParent(floorCursorRoot.transform, false);
            ballObj.transform.localScale = Vector3.one * (cursorBallRadius * 2f);
            if (guideMat != null)
                ballObj.GetComponent<Renderer>().sharedMaterial = guideMat;
            cursorBallTf = ballObj.transform;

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

            GameObject plumbObj = new GameObject("VerticalPlumbLine");
            plumbObj.transform.SetParent(floorCursorRoot.transform, false);
            LineRenderer plumbLr = plumbObj.AddComponent<LineRenderer>();
            plumbLr.useWorldSpace = false;
            plumbLr.positionCount = 2;
            plumbLr.startWidth = 0.01f;
            plumbLr.endWidth = 0.01f;
            plumbLr.SetPosition(0, Vector3.zero);
            plumbLr.SetPosition(1, new Vector3(0f, wallH, 0f));
            if (guideMat != null)
                plumbLr.sharedMaterial = guideMat;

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

    private void EnsureGizmoBuilt()
    {
        if (gizmoRoot != null) return;

        Transform parent = roomBuilder != null && roomBuilder.RoomRoot != null
            ? roomBuilder.RoomRoot
            : trackingOrigin;

        gizmoRoot = new GameObject("RoomCalibrationGizmo");
        gizmoRoot.transform.SetParent(parent, false);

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

        float hw = currentData.width * 0.5f;
        float hd = currentData.depth * 0.5f;
        float h = currentData.wallHeight > 0.5f ? currentData.wallHeight : 2.6f;
        float thickness = roomBuilder != null ? roomBuilder.WallThickness : 0.08f;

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
        Transform root = roomBuilder != null ? roomBuilder.RoomRoot : null;
        if (headTransform != null && root != null)
        {
            float localHeadY = root.InverseTransformPoint(headTransform.position).y;
            handleY = Mathf.Clamp(localHeadY - 0.25f, 0.9f, 1.6f);
        }

        float innerOffsetW = hw - thickness - 0.03f;
        float innerOffsetD = hd - thickness - 0.03f;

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
        float wallH = currentData.wallHeight > 0.5f ? currentData.wallHeight : 2.6f;

        GameObject markerRoot = new GameObject($"CalibCorner_{index}");
        markerRoot.transform.SetParent(trackingOrigin, false);
        markerRoot.transform.localPosition = new Vector3(posXZ.x, currentData.floorY, posXZ.y);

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
        lr.SetPosition(1, new Vector3(0f, wallH, 0f));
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
        lr.SetPosition(0, new Vector3(startXZ.x, currentData.floorY + 0.012f, startXZ.y));
        lr.SetPosition(1, new Vector3(endXZ.x, currentData.floorY + 0.012f, endXZ.y));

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
}