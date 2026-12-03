using System.Collections;
using System.Collections.Generic;
using UnityEngine;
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

    [Header("Startup Corner Calibration")]
    [SerializeField] private bool calibrateOnStartup = true;
    [SerializeField] private float controllerTipOffset = 0.06f; // Forward offset from controller center to ring tip
    [SerializeField] private Color guideHighlightColor = new Color(0.1f, 0.95f, 0.35f, 0.95f);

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
        Confirming
    }

    private CalibrationStage currentStage = CalibrationStage.None;
    private readonly List<Vector3> sampledPoints = new List<Vector3>(3);
    private readonly List<GameObject> calibrationVisuals = new List<GameObject>();

    private GameObject roomRoot;
    private GameObject previewBordersRoot;
    private GameObject promptRoot;
    private TextMeshProUGUI promptText;

    private Transform trackingOrigin;
    private Transform headTransform;
    private bool isTransparent;
    private Coroutine fadeCoroutine;

    private bool prevTriggerPressed;
    private bool prevRetryPressed;

    private readonly List<Renderer> roomRenderers = new List<Renderer>();
    private readonly Dictionary<Renderer, Material[]> opaqueMaterialsMap = new Dictionary<Renderer, Material[]>();
    private readonly Dictionary<Renderer, Material[]> transparentMaterialsMap = new Dictionary<Renderer, Material[]>();

    private struct RoomFitResult
    {
        public Vector3 localCenter;
        public float yawDegrees;
        public float width;
        public float depth;
    }

    private void Start()
    {
        XROrigin xrOrigin = FindFirstObjectByType<XROrigin>();
        trackingOrigin = xrOrigin != null ? xrOrigin.transform : transform;

        if (Camera.main != null)
            headTransform = Camera.main.transform;

        // Build initial default room so scene objects always have valid bounds
        BuildDefaultRoom();

        if (calibrateOnStartup)
        {
            StartCornerCalibration();
        }
    }

    private void Update()
    {
        if (!IsCalibrating) return;

        UpdatePromptTransform();
        HandleControllerCalibrationInput();
    }

    private void OnDestroy()
    {
        CleanupCalibrationVisuals();
        if (promptRoot != null) Destroy(promptRoot);
        if (roomRoot != null) Destroy(roomRoot);
    }

    /// <summary>
    /// Starts or restarts the 3-point startup corner calibration workflow.
    /// </summary>
    public void StartCornerCalibration()
    {
        IsCalibrating = true;
        sampledPoints.Clear();
        CleanupCalibrationVisuals();

        // Force transparent mode so the user can see the physical room walls
        isTransparent = true;
        ApplyTransparencyImmediate(true);
        SetTransparentAlpha(0.18f);

        CreateOrShowPrompt();
        SetStage(CalibrationStage.Corner1);
    }

    private void SetStage(CalibrationStage stage)
    {
        currentStage = stage;
        if (promptText == null) return;

        switch (stage)
        {
            case CalibrationStage.Corner1:
                promptText.text =
                    "<b>STEP 1 / 3 : CORNER 1</b>\n" +
                    "Touch the floor at the <b>first wall corner</b> with your Right Controller\n" +
                    "and press <b>Trigger</b>.";
                break;

            case CalibrationStage.Corner2:
                promptText.text =
                    "<b>STEP 2 / 3 : CORNER 2</b>\n" +
                    "Touch the floor at the <b>second corner along the same wall</b>\n" +
                    "and press <b>Trigger</b>.";
                break;

            case CalibrationStage.OppositeWall:
                promptText.text =
                    "<b>STEP 3 / 3 : OPPOSITE WALL</b>\n" +
                    "Touch the floor edge of the <b>opposite wall</b>\n" +
                    "and press <b>Trigger</b>.";
                break;

            case CalibrationStage.Confirming:
                promptText.text =
                    "<b>VERIFY WALLS & ORIENTATION</b>\n" +
                    "Check the green borders against your physical walls.\n" +
                    "Press <b>Trigger</b> to <b>CONFIRM</b>  |  Press <b>Grip / B</b> to <b>RETRY</b>";
                break;
        }
    }

    private void HandleControllerCalibrationInput()
    {
        InputDevice rightHand = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
        if (!rightHand.isValid) return;

        bool triggerPressed = false;
        if (rightHand.TryGetFeatureValue(CommonUsages.triggerButton, out bool trigBtn) && trigBtn)
            triggerPressed = true;
        else if (rightHand.TryGetFeatureValue(CommonUsages.trigger, out float trigVal) && trigVal > 0.75f)
            triggerPressed = true;

        bool retryPressed = false;
        if (rightHand.TryGetFeatureValue(CommonUsages.gripButton, out bool gripBtn) && gripBtn)
            retryPressed = true;
        else if (rightHand.TryGetFeatureValue(CommonUsages.secondaryButton, out bool secBtn) && secBtn)
            retryPressed = true;

        bool triggerJustPressed = triggerPressed && !prevTriggerPressed;
        bool retryJustPressed = retryPressed && !prevRetryPressed;

        prevTriggerPressed = triggerPressed;
        prevRetryPressed = retryPressed;

        if (retryJustPressed && currentStage != CalibrationStage.Corner1)
        {
            StartCornerCalibration();
            return;
        }

        if (!triggerJustPressed) return;

        if (currentStage == CalibrationStage.Confirming)
        {
            ConfirmCalibration();
            return;
        }

        if (!TryGetControllerTipInTrackingSpace(rightHand, out Vector3 tipPos))
            return;

        sampledPoints.Add(tipPos);
        SpawnCornerMarker(tipPos, sampledPoints.Count);

        if (sampledPoints.Count == 1)
        {
            SetStage(CalibrationStage.Corner2);
        }
        else if (sampledPoints.Count == 2)
        {
            SpawnEdgeLine(sampledPoints[0], sampledPoints[1]);
            SetStage(CalibrationStage.OppositeWall);
        }
        else if (sampledPoints.Count >= 3)
        {
            RoomFitResult fit = ComputeRoomFromThreePoints(sampledPoints[0], sampledPoints[1], sampledPoints[2]);
            CreateFourWallRoom(fit);

            // Keep room semi-transparent during visual verification and highlight all wall edges
            ApplyTransparencyImmediate(true);
            SetTransparentAlpha(0.22f);
            BuildWallVerificationBorders(fit);

            SetStage(CalibrationStage.Confirming);
        }
    }

    private void ConfirmCalibration()
    {
        IsCalibrating = false;
        currentStage = CalibrationStage.None;

        CleanupCalibrationVisuals();
        if (promptRoot != null)
            promptRoot.SetActive(false);

        // Return to Normal VR (opaque) mode once confirmed
        isTransparent = false;
        ApplyTransparencyImmediate(false);
    }

    private bool TryGetControllerTipInTrackingSpace(InputDevice device, out Vector3 tipLocalPos)
    {
        tipLocalPos = Vector3.zero;
        if (!device.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 devPos))
            return false;

        Quaternion devRot = Quaternion.identity;
        device.TryGetFeatureValue(CommonUsages.deviceRotation, out devRot);

        tipLocalPos = devPos + (devRot * Vector3.forward) * controllerTipOffset;
        return true;
    }

    /// <summary>
    /// Computes exact 90-degree aligned room center, orientation, width, depth, and floor height
    /// from 2 corners on Wall 1 (p1, p2) and 1 point on the opposite wall (p3).
    /// </summary>
    private RoomFitResult ComputeRoomFromThreePoints(Vector3 p1, Vector3 p2, Vector3 p3)
    {
        Vector2 a = new Vector2(p1.x, p1.z);
        Vector2 b = new Vector2(p2.x, p2.z);
        Vector2 c = new Vector2(p3.x, p3.z);

        Vector2 wall1Vec = b - a;
        float wall1Len = wall1Vec.magnitude;
        Vector2 dirU = wall1Len > 1e-4f ? (wall1Vec / wall1Len) : Vector2.right;

        // Perpendicular direction toward the opposite wall point c
        Vector2 dirV = new Vector2(-dirU.y, dirU.x);
        float signedDepth = Vector2.Dot(c - a, dirV);
        if (signedDepth < 0f)
        {
            dirV = -dirV;
            signedDepth = -signedDepth;
        }

        Vector2 center2D = a + dirU * (wall1Len * 0.5f) + dirV * (signedDepth * 0.5f);
        float floorY = (p1.y + p2.y + p3.y) / 3f;
        float theta = Mathf.Atan2(dirU.y, dirU.x);

        float finalW = Mathf.Max(1.2f, wall1Len - 2f * inwardMargin);
        float finalD = Mathf.Max(1.2f, signedDepth - 2f * inwardMargin);

        return new RoomFitResult
        {
            localCenter = new Vector3(center2D.x, floorY, center2D.y),
            yawDegrees = -theta * Mathf.Rad2Deg,
            width = finalW,
            depth = finalD
        };
    }

    private void BuildDefaultRoom()
    {
        RoomFitResult fit = new RoomFitResult
        {
            localCenter = Vector3.zero,
            yawDegrees = 0f,
            width = Mathf.Max(1.2f, fallbackSize.x - 2f * inwardMargin),
            depth = Mathf.Max(1.2f, fallbackSize.y - 2f * inwardMargin)
        };
        CreateFourWallRoom(fit);
    }

    private void CreateFourWallRoom(RoomFitResult fit)
    {
        if (roomRoot != null)
            Destroy(roomRoot);

        roomRenderers.Clear();
        opaqueMaterialsMap.Clear();
        transparentMaterialsMap.Clear();

        roomRoot = new GameObject("VirtualRoom");
        Transform parent = trackingOrigin != null ? trackingOrigin : transform;
        roomRoot.transform.SetParent(parent, false);
        roomRoot.transform.localPosition = fit.localCenter;
        roomRoot.transform.localRotation = Quaternion.Euler(0f, fit.yawDegrees, 0f);

        float halfW = fit.width * 0.5f;
        float halfD = fit.depth * 0.5f;
        float halfH = wallHeight * 0.5f;

        CreateSurface("Floor", new Vector3(0f, -0.025f, 0f), new Vector3(fit.width, 0.05f, fit.depth), floorMaterial);
        CreateSurface("Ceiling", new Vector3(0f, wallHeight + 0.025f, 0f), new Vector3(fit.width, 0.05f, fit.depth), ceilingMaterial);

        float insetHalfW = halfW - wallThickness * 0.5f;
        float insetHalfD = halfD - wallThickness * 0.5f;

        CreateSurface("Wall_North", new Vector3(0f, halfH, insetHalfD), new Vector3(fit.width, wallHeight, wallThickness), wallMaterial);
        CreateSurface("Wall_South", new Vector3(0f, halfH, -insetHalfD), new Vector3(fit.width, wallHeight, wallThickness), wallMaterial);
        CreateSurface("Wall_East", new Vector3(insetHalfW, halfH, 0f), new Vector3(wallThickness, wallHeight, fit.depth), wallMaterial);
        CreateSurface("Wall_West", new Vector3(-insetHalfW, halfH, 0f), new Vector3(wallThickness, wallHeight, fit.depth), wallMaterial);

        GameObject lightObj = new GameObject("RoomLight");
        lightObj.transform.SetParent(roomRoot.transform, false);
        lightObj.transform.localPosition = new Vector3(0f, wallHeight - 0.25f, 0f);
        Light pointLight = lightObj.AddComponent<Light>();
        pointLight.type = LightType.Point;
        pointLight.range = Mathf.Max(fit.width, fit.depth) * 1.5f;
        pointLight.intensity = 1.2f;

        RegisterExtraRenderers();

        if (isTransparent)
            ApplyTransparencyImmediate(true);
    }

    private void SpawnCornerMarker(Vector3 trackingPos, int index)
    {
        GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        marker.name = $"CalibCorner_{index}";
        Destroy(marker.GetComponent<Collider>());

        Transform parent = trackingOrigin != null ? trackingOrigin : transform;
        marker.transform.SetParent(parent, false);
        marker.transform.localPosition = trackingPos;
        marker.transform.localScale = Vector3.one * 0.06f;

        Renderer r = marker.GetComponent<Renderer>();
        Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
        if (unlit != null)
        {
            Material m = new Material(unlit);
            m.color = guideHighlightColor;
            r.sharedMaterial = m;
        }

        calibrationVisuals.Add(marker);
    }

    private void SpawnEdgeLine(Vector3 startTrackingPos, Vector3 endTrackingPos)
    {
        GameObject lineObj = new GameObject("CalibWall1Line");
        Transform parent = trackingOrigin != null ? trackingOrigin : transform;
        lineObj.transform.SetParent(parent, false);

        LineRenderer lr = lineObj.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.positionCount = 2;
        lr.startWidth = 0.015f;
        lr.endWidth = 0.015f;
        lr.SetPosition(0, startTrackingPos);
        lr.SetPosition(1, endTrackingPos);

        Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
        if (unlit != null)
        {
            Material m = new Material(unlit);
            m.color = guideHighlightColor;
            lr.sharedMaterial = m;
        }

        calibrationVisuals.Add(lineObj);
    }

    private void BuildWallVerificationBorders(RoomFitResult fit)
    {
        if (previewBordersRoot != null)
            Destroy(previewBordersRoot);

        previewBordersRoot = new GameObject("CalibrationBorderPreview");
        previewBordersRoot.transform.SetParent(roomRoot.transform, false);

        float hw = fit.width * 0.5f;
        float hd = fit.depth * 0.5f;
        float h = wallHeight;

        Vector3[] floorCorners =
        {
            new Vector3(-hw, 0.01f, -hd),
            new Vector3( hw, 0.01f, -hd),
            new Vector3( hw, 0.01f,  hd),
            new Vector3(-hw, 0.01f,  hd)
        };

        Vector3[] ceilCorners =
        {
            new Vector3(-hw, h, -hd),
            new Vector3( hw, h, -hd),
            new Vector3( hw, h,  hd),
            new Vector3(-hw, h,  hd)
        };

        // Floor perimeter, ceiling perimeter, and 4 vertical corner edges
        AddBorderLoop(previewBordersRoot.transform, floorCorners, true, 0.018f);
        AddBorderLoop(previewBordersRoot.transform, ceilCorners, true, 0.015f);
        for (int i = 0; i < 4; i++)
        {
            AddBorderLoop(previewBordersRoot.transform, new[] { floorCorners[i], ceilCorners[i] }, false, 0.015f);
        }

        calibrationVisuals.Add(previewBordersRoot);
    }

    private void AddBorderLoop(Transform parent, Vector3[] pts, bool loop, float width)
    {
        GameObject go = new GameObject("BorderSegment");
        go.transform.SetParent(parent, false);
        LineRenderer lr = go.AddComponent<LineRenderer>();
        lr.useWorldSpace = false;
        lr.loop = loop;
        lr.positionCount = pts.Length;
        lr.startWidth = width;
        lr.endWidth = width;
        lr.SetPositions(pts);

        Shader unlit = Shader.Find("Universal Render Pipeline/Unlit");
        if (unlit != null)
        {
            Material m = new Material(unlit);
            m.color = guideHighlightColor;
            lr.sharedMaterial = m;
        }
    }

    private void CleanupCalibrationVisuals()
    {
        for (int i = 0; i < calibrationVisuals.Count; i++)
        {
            if (calibrationVisuals[i] != null)
                Destroy(calibrationVisuals[i]);
        }
        calibrationVisuals.Clear();
        previewBordersRoot = null;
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
        canvasRect.sizeDelta = new Vector2(720f, 240f);
        promptRoot.transform.localScale = Vector3.one * 0.0012f;

        GameObject bgObj = new GameObject("Background");
        bgObj.transform.SetParent(promptRoot.transform, false);
        UnityEngine.UI.Image bgImg = bgObj.AddComponent<UnityEngine.UI.Image>();
        bgImg.color = new Color(0.08f, 0.1f, 0.14f, 0.88f);
        RectTransform bgRect = bgObj.GetComponent<RectTransform>();
        bgRect.anchorMin = Vector2.zero;
        bgRect.anchorMax = Vector2.one;
        bgRect.offsetMin = Vector2.zero;
        bgRect.offsetMax = Vector2.zero;

        GameObject textObj = new GameObject("InstructionText");
        textObj.transform.SetParent(promptRoot.transform, false);
        promptText = textObj.AddComponent<TextMeshProUGUI>();
        promptText.alignment = TextAlignmentOptions.Center;
        promptText.fontSize = 30f;
        promptText.color = Color.white;
        promptText.enableWordWrapping = true;

        RectTransform textRect = textObj.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(28f, 20f);
        textRect.offsetMax = new Vector2(-28f, -20f);
    }

    private void UpdatePromptTransform()
    {
        if (promptRoot == null || headTransform == null) return;

        Vector3 flatForward = Vector3.ProjectOnPlane(headTransform.forward, Vector3.up);
        if (flatForward.sqrMagnitude < 1e-4f)
            flatForward = Vector3.forward;
        flatForward.Normalize();

        Vector3 targetPos = headTransform.position + flatForward * 1.25f + Vector3.down * 0.18f;
        promptRoot.transform.position = Vector3.Lerp(promptRoot.transform.position, targetPos, Time.deltaTime * 6f);
        promptRoot.transform.rotation = Quaternion.LookRotation(promptRoot.transform.position - headTransform.position);
    }

    private void CreateSurface(string surfaceName, Vector3 localPos, Vector3 scale, Material mat)
    {
        GameObject obj = GameObject.CreatePrimitive(PrimitiveType.Cube);
        obj.name = surfaceName;
        obj.transform.SetParent(roomRoot.transform, false);
        obj.transform.localPosition = localPos;
        obj.transform.localScale = scale;

        Renderer rend = obj.GetComponent<Renderer>();
        if (mat != null)
            rend.sharedMaterial = mat;

        RegisterRenderer(rend);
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
        // Ignore external mode toggles while startup calibration is actively running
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