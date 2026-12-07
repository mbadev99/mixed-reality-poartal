using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Unity.XR.CoreUtils;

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

    [Header("Transparency Settings")]
    [SerializeField] private Material roomTransparentTemplate;
    [Range(0.01f, 0.95f)]
    [SerializeField] private float transparentAlpha = 0.08f;
    [SerializeField] private float fadeDuration = 0.25f;
    [SerializeField] private List<Renderer> extraVRRenderers = new List<Renderer>();

    public Transform RoomRoot => roomRoot != null ? roomRoot.transform : null;
    public float WallHeight => wallHeight;
    public float WallThickness => wallThickness;
    public float InwardMargin => inwardMargin;
    public Vector2 FallbackSize => fallbackSize;
    public RoomCalibrationData CurrentRoomData => currentData;

    private GameObject roomRoot;
    private Transform floorTf;
    private Transform ceilingTf;
    private Transform wallNorthTf;
    private Transform wallSouthTf;
    private Transform wallEastTf;
    private Transform wallWestTf;
    private Light roomPointLight;

    private Transform trackingOrigin;
    private RoomCalibrator calibrator;
    private RoomCalibrationData currentData;
    private bool isTransparent;
    private Coroutine fadeCoroutine;

    private readonly List<Renderer> roomRenderers = new List<Renderer>();
    private readonly Dictionary<Renderer, Material[]> opaqueMaterialsMap = new Dictionary<Renderer, Material[]>();
    private readonly Dictionary<Renderer, Material[]> transparentMaterialsMap = new Dictionary<Renderer, Material[]>();

    private void Awake()
    {
        ResolveTrackingOrigin();
        calibrator = GetComponent<RoomCalibrator>();
        if (calibrator == null)
            calibrator = FindFirstObjectByType<RoomCalibrator>();
    }

    private void Start()
    {
        EnsureRoomHierarchyBuilt();

        // If no calibrator is active in the scene, apply default fallback dimensions immediately
        if (calibrator == null)
        {
            ApplyCalibration(CreateDefaultData());
        }
    }

    private void OnDestroy()
    {
        if (roomRoot != null)
            Destroy(roomRoot);
    }

    public RoomCalibrationData CreateDefaultData()
    {
        return new RoomCalibrationData
        {
            centerXZ = Vector2.zero,
            floorY = 0f,
            yawDegrees = 0f,
            width = Mathf.Max(1.2f, fallbackSize.x - 2f * inwardMargin),
            depth = Mathf.Max(1.2f, fallbackSize.y - 2f * inwardMargin),
            wallHeight = wallHeight
        };
    }

    private void ResolveTrackingOrigin()
    {
        if (trackingOrigin != null) return;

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
    }

    public void EnsureRoomHierarchyBuilt()
    {
        if (roomRoot != null) return;

        ResolveTrackingOrigin();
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

    /// <summary>
    /// Updates room position, rotation, wall dimensions, and interior props from calibrated data.
    /// </summary>
    public void ApplyCalibration(RoomCalibrationData data)
    {
        EnsureRoomHierarchyBuilt();
        currentData = data;
        float h = data.wallHeight > 0.5f ? data.wallHeight : wallHeight;

        roomRoot.transform.localPosition = new Vector3(data.centerXZ.x, data.floorY, data.centerXZ.y);
        roomRoot.transform.localRotation = Quaternion.Euler(0f, data.yawDegrees, 0f);

        float halfW = data.width * 0.5f;
        float halfD = data.depth * 0.5f;
        float halfH = h * 0.5f;

        floorTf.localPosition = new Vector3(0f, -0.025f, 0f);
        floorTf.localScale = new Vector3(data.width, 0.05f, data.depth);

        ceilingTf.localPosition = new Vector3(0f, h + 0.025f, 0f);
        ceilingTf.localScale = new Vector3(data.width, 0.05f, data.depth);

        float insetHalfW = halfW - wallThickness * 0.5f;
        float insetHalfD = halfD - wallThickness * 0.5f;

        wallNorthTf.localPosition = new Vector3(0f, halfH, insetHalfD);
        wallNorthTf.localScale = new Vector3(data.width, h, wallThickness);

        wallSouthTf.localPosition = new Vector3(0f, halfH, -insetHalfD);
        wallSouthTf.localScale = new Vector3(data.width, h, wallThickness);

        wallEastTf.localPosition = new Vector3(insetHalfW, halfH, 0f);
        wallEastTf.localScale = new Vector3(wallThickness, h, data.depth);

        wallWestTf.localPosition = new Vector3(-insetHalfW, halfH, 0f);
        wallWestTf.localScale = new Vector3(wallThickness, h, data.depth);

        if (roomPointLight != null)
        {
            roomPointLight.transform.localPosition = new Vector3(0f, h - 0.25f, 0f);
            roomPointLight.range = Mathf.Max(data.width, data.depth) * 1.5f;
        }

        BuildOrUpdateEnvironmentProps(data);
    }

    /// <summary>
    /// Hook for spawning and positioning 3D FBX environment objects relative to RoomRoot and room dimensions.
    /// Call RegisterObjectRenderers(spawnedObj) on any spawned FBX so it fades properly in Transparent mode.
    /// </summary>
    protected virtual void BuildOrUpdateEnvironmentProps(RoomCalibrationData data)
    {
        // Place FBX furniture/decor generation or layout updates here after merging the environment branch.
    }

    public void SetRoomVisible(bool visible)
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

    public void SetRoomCollidersEnabled(bool enabled, Transform excludedSubtree = null)
    {
        if (roomRoot == null) return;
        Collider[] cols = roomRoot.GetComponentsInChildren<Collider>(true);
        for (int i = 0; i < cols.Length; i++)
        {
            if (excludedSubtree != null && cols[i].transform.IsChildOf(excludedSubtree))
                continue;

            cols[i].enabled = enabled;
        }
    }

    /// <summary>
    /// Used by RoomCalibrator to force immediate semi-transparency during Stage 4 wall adjustment.
    /// </summary>
    public void SetCalibrationPreviewTransparency(bool transparent, float previewAlpha = -1f)
    {
        if (fadeCoroutine != null)
        {
            StopCoroutine(fadeCoroutine);
            fadeCoroutine = null;
        }

        isTransparent = transparent;
        ApplyTransparencyImmediate(transparent);
        if (transparent)
        {
            float targetAlpha = previewAlpha > 0f ? Mathf.Min(previewAlpha, transparentAlpha) : transparentAlpha;
            SetTransparentAlpha(targetAlpha);
        }
    }

    public void SetRoomTransparent(bool transparent)
    {
        if (calibrator != null && calibrator.IsCalibrating) return;

        isTransparent = transparent;
        if (fadeCoroutine != null)
            StopCoroutine(fadeCoroutine);

        fadeCoroutine = StartCoroutine(FadeRoomRoutine(transparent));
    }

    /// <summary>
    /// Registers all MeshRenderers/Renderers under a spawned 3D FBX object for transparent mode toggling.
    /// </summary>
    public void RegisterObjectRenderers(GameObject targetRoot)
    {
        if (targetRoot == null) return;
        Renderer[] renderers = targetRoot.GetComponentsInChildren<Renderer>(true);
        for (int i = 0; i < renderers.Length; i++)
        {
            RegisterRenderer(renderers[i]);
        }

        if (isTransparent)
            ApplyTransparencyImmediate(true);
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

    public void RegisterRenderer(Renderer rend)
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
                ApplyAlphaToMaterial(clone, origMats[i], transparentAlpha);
                transMats[i] = clone;
            }
            transparentMaterialsMap[rend] = transMats;
        }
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
                if (mats[i] != null)
                    ApplyAlphaToMaterial(mats[i], null, alpha);
            }
        }
    }

    private static void ApplyAlphaToMaterial(Material targetMat, Material sourceMat, float alpha)
    {
        if (targetMat.HasProperty("_BaseColor"))
        {
            Color c = (sourceMat != null && sourceMat.HasProperty("_BaseColor"))
                ? sourceMat.GetColor("_BaseColor")
                : targetMat.GetColor("_BaseColor");
            c.a = alpha;
            targetMat.SetColor("_BaseColor", c);
        }

        if (targetMat.HasProperty("_Color"))
        {
            Color c = (sourceMat != null && sourceMat.HasProperty("_Color"))
                ? sourceMat.GetColor("_Color")
                : targetMat.GetColor("_Color");
            c.a = alpha;
            targetMat.SetColor("_Color", c);
        }
    }
}