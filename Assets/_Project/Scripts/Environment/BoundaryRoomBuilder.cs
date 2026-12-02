using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

public class BoundaryRoomBuilder : MonoBehaviour
{
    [Header("Room Dimensions")]
    [SerializeField] private float wallHeight = 2.7f;
    [SerializeField] private float wallThickness = 0.1f;
    [SerializeField] private float extraExpansion = 0.35f;

    [Header("Fallback Size")]
    [SerializeField] private float fallbackWidth = 3.5f;
    [SerializeField] private float fallbackDepth = 3.5f;

    [Header("Parts & Appearance")]
    [SerializeField] private bool createFloor = true;
    [SerializeField] private bool createCeiling = true;
    [SerializeField] private bool addInteriorLight = true;
    [SerializeField] private Material wallMaterial;
    [SerializeField] private Material floorMaterial;
    [SerializeField] private Material ceilingMaterial;

    [Header("Transparency Mode")]
    [Tooltip("متریال RoomTransparentTemplate (با Surface Type = Transparent) را اینجا بیندازید")]
    [SerializeField] private Material transparentMaterialTemplate;
    [Range(0.05f, 0.9f)]
    [Tooltip("میزان نمایان بودن اتاق در حالت شفاف (مثلا 0.25 یعنی ۲۵ درصد اتاق و ۷۵ درصد دنیای واقعی)")]
    [SerializeField] private float transparentAlpha = 0.25f;
    [SerializeField] private float fadeDuration = 0.35f;
    [Tooltip("اختیاری: اشیای مجازی دیگر داخل اتاق که می‌خواهید هم‌زمان شفاف شوند")]
    [SerializeField] private Renderer[] extraVRRenderers;

    private class PanelMaterialData
    {
        public Renderer renderer;
        public Material opaqueMaterial;
        public Material transparentMaterial;
        public Color baseColor;
    }

    private readonly List<XRInputSubsystem> inputSubsystems = new List<XRInputSubsystem>();
    private readonly List<Vector3> boundaryPoints = new List<Vector3>();
    private readonly List<PanelMaterialData> trackedRenderers = new List<PanelMaterialData>();

    private XRInputSubsystem activeSubsystem;
    private GameObject roomRoot;
    private Transform trackingOrigin;
    private Coroutine fadeCoroutine;
    private bool isTransparentMode;
    private float currentAlpha = 1f;

    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
    private static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");

    private IEnumerator Start()
    {
        var xrOrigin = FindFirstObjectByType<Unity.XR.CoreUtils.XROrigin>();
        trackingOrigin = xrOrigin != null ? xrOrigin.transform : transform;

        float timeout = 3f;
        bool gotBoundary = false;

        while (timeout > 0f && !gotBoundary)
        {
            gotBoundary = TryReadBoundaryPoints();
            if (!gotBoundary)
            {
                timeout -= Time.deltaTime;
                yield return null;
            }
        }

        if (gotBoundary)
            BuildRoomFromPoints(boundaryPoints);
        else
            BuildFallbackRoom();
    }

    private void OnDestroy()
    {
        if (activeSubsystem != null)
            activeSubsystem.boundaryChanged -= OnBoundaryChanged;

        CleanupTrackedMaterials();

        if (roomRoot != null)
            Destroy(roomRoot);
    }

    public void SetRoomTransparent(bool transparent)
    {
        isTransparentMode = transparent;

        if (trackedRenderers.Count == 0)
        {
            currentAlpha = transparent ? transparentAlpha : 1f;
            return;
        }

        if (fadeCoroutine != null)
            StopCoroutine(fadeCoroutine);

        fadeCoroutine = StartCoroutine(FadeRoomRoutine(transparent));
    }

    private IEnumerator FadeRoomRoutine(bool toTransparent)
    {
        float startAlpha = currentAlpha;
        float targetAlpha = toTransparent ? transparentAlpha : 1f;

        ApplyMaterialMode(useTransparent: true, startAlpha);

        float elapsed = 0f;
        while (elapsed < fadeDuration)
        {
            elapsed += Time.deltaTime;
            float t = fadeDuration > 0f ? Mathf.Clamp01(elapsed / fadeDuration) : 1f;
            currentAlpha = Mathf.Lerp(startAlpha, targetAlpha, t);
            SetTransparentAlpha(currentAlpha);
            yield return null;
        }

        currentAlpha = targetAlpha;

        if (toTransparent)
            SetTransparentAlpha(targetAlpha);
        else
            ApplyMaterialMode(useTransparent: false, 1f);

        fadeCoroutine = null;
    }

    private void ApplyMaterialMode(bool useTransparent, float alpha)
    {
        foreach (var item in trackedRenderers)
        {
            if (item.renderer == null) continue;

            if (useTransparent)
            {
                SetMaterialAlpha(item.transparentMaterial, item.baseColor, alpha);
                item.renderer.sharedMaterial = item.transparentMaterial;
            }
            else
            {
                item.renderer.sharedMaterial = item.opaqueMaterial;
            }
        }
    }

    private void SetTransparentAlpha(float alpha)
    {
        foreach (var item in trackedRenderers)
        {
            if (item.transparentMaterial != null)
                SetMaterialAlpha(item.transparentMaterial, item.baseColor, alpha);
        }
    }

    private void SetMaterialAlpha(Material mat, Color baseColor, float alpha)
    {
        Color c = baseColor;
        c.a = alpha;
        if (mat.HasProperty(BaseColorId))
            mat.SetColor(BaseColorId, c);
        else if (mat.HasProperty(ColorId))
            mat.SetColor(ColorId, c);
    }

    private void RegisterRenderer(Renderer rend)
    {
        if (rend == null) return;

        Material opaqueMat = rend.sharedMaterial;
        Color baseColor = Color.white;

        if (opaqueMat != null)
        {
            if (opaqueMat.HasProperty(BaseColorId))
                baseColor = opaqueMat.GetColor(BaseColorId);
            else if (opaqueMat.HasProperty(ColorId))
                baseColor = opaqueMat.GetColor(ColorId);
        }

        Material transMat = CreateTransparentClone(opaqueMat, baseColor);

        trackedRenderers.Add(new PanelMaterialData
        {
            renderer = rend,
            opaqueMaterial = opaqueMat,
            transparentMaterial = transMat,
            baseColor = baseColor
        });
    }

    private Material CreateTransparentClone(Material sourceOpaque, Color baseColor)
    {
        Material mat;

        if (transparentMaterialTemplate != null)
        {
            mat = new Material(transparentMaterialTemplate);
            if (sourceOpaque != null)
            {
                if (sourceOpaque.HasProperty(BaseMapId) && mat.HasProperty(BaseMapId))
                    mat.SetTexture(BaseMapId, sourceOpaque.GetTexture(BaseMapId));
                if (sourceOpaque.HasProperty(SmoothnessId) && mat.HasProperty(SmoothnessId))
                    mat.SetFloat(SmoothnessId, sourceOpaque.GetFloat(SmoothnessId));
            }
        }
        else
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
            mat = sourceOpaque != null ? new Material(sourceOpaque) : new Material(urpLit);
            mat.SetFloat("_Surface", 1f);
            mat.SetFloat("_Blend", 0f);
            mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_SrcBlendAlpha", (int)BlendMode.One);
            mat.SetInt("_DstBlendAlpha", (int)BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_ZWrite", 0);
            mat.DisableKeyword("_ALPHATEST_ON");
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Transparent;
        }

        SetMaterialAlpha(mat, baseColor, currentAlpha);
        return mat;
    }

    private void CleanupTrackedMaterials()
    {
        foreach (var item in trackedRenderers)
        {
            if (item.renderer != null && item.opaqueMaterial != null)
                item.renderer.sharedMaterial = item.opaqueMaterial;

            if (item.transparentMaterial != null)
                Destroy(item.transparentMaterial);
        }
        trackedRenderers.Clear();
    }

    private void OnBoundaryChanged(XRInputSubsystem subsystem)
    {
        boundaryPoints.Clear();
        if (subsystem.TryGetBoundaryPoints(boundaryPoints) && boundaryPoints.Count >= 3)
            BuildRoomFromPoints(boundaryPoints);
    }

    private bool TryReadBoundaryPoints()
    {
        inputSubsystems.Clear();
        SubsystemManager.GetSubsystems(inputSubsystems);

        foreach (var subsystem in inputSubsystems)
        {
            if (subsystem != null && subsystem.running)
            {
                if (activeSubsystem != subsystem)
                {
                    if (activeSubsystem != null)
                        activeSubsystem.boundaryChanged -= OnBoundaryChanged;
                    activeSubsystem = subsystem;
                    activeSubsystem.boundaryChanged += OnBoundaryChanged;
                }

                boundaryPoints.Clear();
                if (subsystem.TryGetBoundaryPoints(boundaryPoints) && boundaryPoints.Count >= 3)
                    return true;
            }
        }
        return false;
    }

    private void BuildRoomFromPoints(List<Vector3> points)
    {
        float minX = float.MaxValue, maxX = float.MinValue;
        float minZ = float.MaxValue, maxZ = float.MinValue;

        foreach (var p in points)
        {
            if (p.x < minX) minX = p.x;
            if (p.x > maxX) maxX = p.x;
            if (p.z < minZ) minZ = p.z;
            if (p.z > maxZ) maxZ = p.z;
        }

        float width = Mathf.Max(1.2f, (maxX - minX) + extraExpansion * 2f);
        float depth = Mathf.Max(1.2f, (maxZ - minZ) + extraExpansion * 2f);
        Vector3 center = new Vector3((minX + maxX) * 0.5f, 0f, (minZ + maxZ) * 0.5f);

        CreateFourWallRoom(center, width, depth);
    }

    private void BuildFallbackRoom()
    {
        CreateFourWallRoom(Vector3.zero, fallbackWidth, fallbackDepth);
    }

    private void CreateFourWallRoom(Vector3 center, float width, float depth)
    {
        if (fadeCoroutine != null)
        {
            StopCoroutine(fadeCoroutine);
            fadeCoroutine = null;
        }

        CleanupTrackedMaterials();

        if (roomRoot != null)
            Destroy(roomRoot);

        roomRoot = new GameObject("VirtualRoom");
        Transform parent = trackingOrigin != null ? trackingOrigin : transform;
        roomRoot.transform.SetParent(parent, false);
        roomRoot.transform.localPosition = center;
        roomRoot.transform.localRotation = Quaternion.identity;

        float halfW = width * 0.5f;
        float halfD = depth * 0.5f;
        float halfH = wallHeight * 0.5f;
        float halfT = wallThickness * 0.5f;

        CreatePanel("Wall_Front", new Vector3(0f, halfH, halfD + halfT), new Vector3(width + wallThickness * 2f, wallHeight, wallThickness), wallMaterial);
        CreatePanel("Wall_Back", new Vector3(0f, halfH, -(halfD + halfT)), new Vector3(width + wallThickness * 2f, wallHeight, wallThickness), wallMaterial);
        CreatePanel("Wall_Right", new Vector3(halfW + halfT, halfH, 0f), new Vector3(wallThickness, wallHeight, depth), wallMaterial);
        CreatePanel("Wall_Left", new Vector3(-(halfW + halfT), halfH, 0f), new Vector3(wallThickness, wallHeight, depth), wallMaterial);

        if (createFloor)
            CreatePanel("Floor", new Vector3(0f, -halfT, 0f), new Vector3(width, wallThickness, depth), floorMaterial != null ? floorMaterial : wallMaterial);

        if (createCeiling)
            CreatePanel("Ceiling", new Vector3(0f, wallHeight + halfT, 0f), new Vector3(width, wallThickness, depth), ceilingMaterial != null ? ceilingMaterial : wallMaterial);

        if (extraVRRenderers != null)
        {
            foreach (var rend in extraVRRenderers)
                RegisterRenderer(rend);
        }

        if (addInteriorLight)
        {
            GameObject lightObj = new GameObject("RoomLight");
            lightObj.transform.SetParent(roomRoot.transform, false);
            lightObj.transform.localPosition = new Vector3(0f, wallHeight - 0.3f, 0f);
            Light pointLight = lightObj.AddComponent<Light>();
            pointLight.type = LightType.Point;
            pointLight.range = Mathf.Max(width, depth, wallHeight) * 2.5f;
            pointLight.intensity = 1.6f;
            pointLight.shadows = LightShadows.None;
        }

        currentAlpha = isTransparentMode ? transparentAlpha : 1f;
        ApplyMaterialMode(isTransparentMode, currentAlpha);
    }

    private void CreatePanel(string panelName, Vector3 localPos, Vector3 scale, Material mat)
    {
        GameObject panel = GameObject.CreatePrimitive(PrimitiveType.Cube);
        panel.name = panelName;
        panel.transform.SetParent(roomRoot.transform, false);
        panel.transform.localPosition = localPos;
        panel.transform.localRotation = Quaternion.identity;
        panel.transform.localScale = scale;

        MeshRenderer rend = panel.GetComponent<MeshRenderer>();
        if (mat != null)
            rend.sharedMaterial = mat;

        RegisterRenderer(rend);
    }
}