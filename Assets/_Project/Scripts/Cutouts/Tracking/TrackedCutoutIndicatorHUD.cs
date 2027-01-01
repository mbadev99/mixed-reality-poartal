using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace PoARtal.Cutouts.Tracking
{
    /// <summary>
    /// World-space VR HUD that displays directional arrows for off-screen tracked cutouts
    /// and status badges for frozen cutouts whose tracking signal is temporarily lost.
    /// </summary>
    [DefaultExecutionOrder(200)]
    [DisallowMultipleComponent]
    public sealed class TrackedCutoutIndicatorHUD : MonoBehaviour
    {
        [Header("Camera & Placement")]
        [Tooltip("Automatically falls back to Camera.main if left unassigned.")]
        [SerializeField] private Transform headCamera;
        [Tooltip("Distance of the HUD plane in front of the user's head (meters).")]
        [SerializeField, Range(0.5f, 1.5f)] private float hudDistance = 0.85f;
        [Tooltip("Central view cone half-angle (degrees). Cutouts outside this angle show a directional arrow.")]
        [SerializeField, Range(12f, 45f)] private float offScreenAngleDeg = 26f;
        [Tooltip("Horizontal and vertical radii of the indicator ellipse on the HUD plane (meters).")]
        [SerializeField] private Vector2 ringRadiusMeters = new(0.30f, 0.20f);

        [Header("Behavior")]
        [SerializeField] private bool showOffScreenActive = true;
        [SerializeField] private bool showOffScreenFrozen = true;
        [SerializeField] private bool showOnScreenFrozenBadge = true;
        [SerializeField] private bool showDistance = true;

        [Header("Appearance")]
        [Tooltip("Optional: uses a procedurally generated arrow sprite if left unassigned.")]
        [SerializeField] private Sprite customArrowSprite;
        [Tooltip("Optional: uses a procedurally generated frozen badge sprite if left unassigned.")]
        [SerializeField] private Sprite customFrozenSprite;
        [Tooltip("Optional: TextMeshPro font asset; uses the project default font if left unassigned.")]
        [SerializeField] private TMP_FontAsset fontAsset;
        [SerializeField] private Color activeOffScreenColor = new(0.22f, 0.85f, 0.92f, 0.92f);
        [SerializeField] private Color frozenColor = new(1.0f, 0.64f, 0.14f, 0.95f);
        [SerializeField, Range(20f, 80f)] private float iconSizeMm = 36f;
        [SerializeField, Range(10f, 36f)] private float labelFontSize = 18f;
        [SerializeField, Min(0f)] private float frozenPulseSpeed = 3.2f;

        private const float MetersToCanvasUnits = 1000f; // 1 Canvas unit = 1 mm

        private sealed class IndicatorSlot
        {
            public GameObject rootObject;
            public RectTransform rootRect;
            public RectTransform iconRect;
            public Image iconImage;
            public TMP_Text labelText;
        }

        private readonly List<IndicatorSlot> pool = new();
        private Transform hudRoot;
        private RectTransform canvasRect;
        private Texture2D generatedArrowTex;
        private Sprite generatedArrowSprite;
        private Texture2D generatedFrozenTex;
        private Sprite generatedFrozenSprite;

        private Sprite ArrowSprite => customArrowSprite != null ? customArrowSprite : generatedArrowSprite;
        private Sprite FrozenSprite => customFrozenSprite != null ? customFrozenSprite : generatedFrozenSprite;

        private void Awake()
        {
            CreateProceduralSprites();
            CreateWorldCanvas();
        }

        private void OnDisable()
        {
            HideAllSlots();
            if (hudRoot != null)
                hudRoot.gameObject.SetActive(false);
        }

        private void OnEnable()
        {
            if (hudRoot != null)
                hudRoot.gameObject.SetActive(true);
        }

        private void OnDestroy()
        {
            if (hudRoot != null)
                Destroy(hudRoot.gameObject);

            if (generatedArrowSprite != null) Destroy(generatedArrowSprite);
            if (generatedArrowTex != null) Destroy(generatedArrowTex);
            if (generatedFrozenSprite != null) Destroy(generatedFrozenSprite);
            if (generatedFrozenTex != null) Destroy(generatedFrozenTex);
        }

        private void LateUpdate()
        {
            if (headCamera == null && Camera.main != null)
                headCamera = Camera.main.transform;

            var registry = ObjectTrackerRegistry.Instance;
            if (headCamera == null || registry == null || hudRoot == null)
            {
                HideAllSlots();
                return;
            }

            // Keep the HUD plane cleanly positioned in front of the user's current view.
            hudRoot.SetPositionAndRotation(
                headCamera.position + headCamera.forward * hudDistance,
                headCamera.rotation);

            var cutouts = registry.ActiveCutouts;
            int usedSlots = 0;

            float pulseAlpha = frozenPulseSpeed > 0f
                ? Mathf.Lerp(0.55f, 1.0f, 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * frozenPulseSpeed))
                : 1.0f;

            for (int i = 0; i < cutouts.Count; i++)
            {
                TrackedCutout cutout = cutouts[i];
                if (cutout == null || !cutout.isActiveAndEnabled)
                    continue;

                // Do not distract the user while tracking is intentionally disabled or paused (e.g. Resize / AI Refine).
                if (!cutout.TrackingEnabled || cutout.IsPaused)
                    continue;

                bool isFrozen = cutout.IsFrozen;
                Vector3 toTarget = cutout.transform.position - headCamera.position;
                float distance = toTarget.magnitude;
                if (distance < 0.02f)
                    continue;

                Vector3 localDir = headCamera.InverseTransformDirection(toTarget / distance);
                float angleFromCenter = Vector3.Angle(Vector3.forward, localDir);
                bool isOffScreen = localDir.z <= 0.05f || angleFromCenter > offScreenAngleDeg;

                if (isOffScreen)
                {
                    if (isFrozen && !showOffScreenFrozen) continue;
                    if (!isFrozen && !showOffScreenActive) continue;

                    Vector2 dir2D = new(localDir.x, localDir.y);
                    if (dir2D.sqrMagnitude < 0.0001f)
                        dir2D = Vector2.left; // Directly behind the user: use a stable fallback direction.
                    else
                        dir2D.Normalize();

                    Vector2 posMeters = new(
                        dir2D.x * ringRadiusMeters.x,
                        dir2D.y * ringRadiusMeters.y);

                    float rotZ = Mathf.Atan2(dir2D.y, dir2D.x) * Mathf.Rad2Deg - 90f;

                    Color color = isFrozen ? frozenColor : activeOffScreenColor;
                    if (isFrozen)
                        color.a *= pulseAlpha;

                    string label = BuildLabel(isFrozen, distance);
                    ConfigureSlot(usedSlots++, posMeters, rotZ, ArrowSprite, color, label);
                }
                else if (isFrozen && showOnScreenFrozenBadge)
                {
                    // Project the cutout position onto the HUD plane along the viewer's ray.
                    float depthScale = hudDistance / Mathf.Max(localDir.z, 0.1f);
                    Vector2 posMeters = new(
                        Mathf.Clamp(localDir.x * depthScale, -ringRadiusMeters.x, ringRadiusMeters.x),
                        Mathf.Clamp(localDir.y * depthScale, -ringRadiusMeters.y, ringRadiusMeters.y));

                    Color color = frozenColor;
                    color.a *= pulseAlpha;

                    string label = BuildLabel(true, distance);
                    ConfigureSlot(usedSlots++, posMeters, 0f, FrozenSprite, color, label);
                }
            }

            // Deactivate any unused pooled indicator slots.
            for (int i = usedSlots; i < pool.Count; i++)
            {
                if (pool[i].rootObject.activeSelf)
                    pool[i].rootObject.SetActive(false);
            }
        }

        private string BuildLabel(bool isFrozen, float distanceMeters)
        {
            string dist = showDistance
                ? distanceMeters.ToString("0.0", CultureInfo.InvariantCulture) + "m"
                : string.Empty;

            if (isFrozen)
                return string.IsNullOrEmpty(dist) ? "Frozen" : $"Frozen\n{dist}";

            return dist;
        }

        private void ConfigureSlot(
            int index,
            Vector2 positionMeters,
            float iconRotationZ,
            Sprite sprite,
            Color color,
            string label)
        {
            IndicatorSlot slot = GetOrCreateSlot(index);
            if (!slot.rootObject.activeSelf)
                slot.rootObject.SetActive(true);

            slot.rootRect.anchoredPosition = positionMeters * MetersToCanvasUnits;
            slot.iconRect.sizeDelta = new Vector2(iconSizeMm, iconSizeMm);
            slot.iconRect.localRotation = Quaternion.Euler(0f, 0f, iconRotationZ);

            slot.iconImage.sprite = sprite;
            slot.iconImage.color = color;

            bool hasLabel = !string.IsNullOrEmpty(label);
            slot.labelText.gameObject.SetActive(hasLabel);
            if (hasLabel)
            {
                slot.labelText.text = label;
                slot.labelText.fontSize = labelFontSize;
                slot.labelText.color = color;
                slot.labelText.rectTransform.anchoredPosition = new Vector2(0f, -(iconSizeMm * 0.5f + 16f));
            }
        }

        private IndicatorSlot GetOrCreateSlot(int index)
        {
            while (pool.Count <= index)
                pool.Add(CreateSlot(pool.Count));

            return pool[index];
        }

        private IndicatorSlot CreateSlot(int index)
        {
            var rootObj = new GameObject($"Indicator_{index}", typeof(RectTransform));
            rootObj.layer = hudRoot.gameObject.layer;
            var rootRect = (RectTransform)rootObj.transform;
            rootRect.SetParent(canvasRect, false);
            rootRect.anchorMin = rootRect.anchorMax = rootRect.pivot = new Vector2(0.5f, 0.5f);
            rootRect.sizeDelta = new Vector2(120f, 120f);

            var iconObj = new GameObject("Icon", typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
            iconObj.layer = rootObj.layer;
            var iconRect = (RectTransform)iconObj.transform;
            iconRect.SetParent(rootRect, false);
            iconRect.anchorMin = iconRect.anchorMax = iconRect.pivot = new Vector2(0.5f, 0.5f);
            iconRect.sizeDelta = new Vector2(iconSizeMm, iconSizeMm);

            var iconImage = iconObj.GetComponent<Image>();
            iconImage.raycastTarget = false;
            iconImage.preserveAspect = true;

            var labelObj = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
            labelObj.layer = rootObj.layer;
            var labelRect = (RectTransform)labelObj.transform;
            labelRect.SetParent(rootRect, false);
            labelRect.anchorMin = labelRect.anchorMax = labelRect.pivot = new Vector2(0.5f, 0.5f);
            labelRect.sizeDelta = new Vector2(140f, 44f);
            labelRect.anchoredPosition = new Vector2(0f, -(iconSizeMm * 0.5f + 16f));

            var labelText = labelObj.GetComponent<TextMeshProUGUI>();
            if (fontAsset != null)
                labelText.font = fontAsset;
            labelText.alignment = TextAlignmentOptions.Center;
            labelText.fontSize = labelFontSize;
            labelText.raycastTarget = false;
            labelText.textWrappingMode = TextWrappingModes.NoWrap;

            rootObj.SetActive(false);

            return new IndicatorSlot
            {
                rootObject = rootObj,
                rootRect = rootRect,
                iconRect = iconRect,
                iconImage = iconImage,
                labelText = labelText
            };
        }

        private void CreateWorldCanvas()
        {
            // Intentionally omits GraphicRaycaster so the HUD never intercepts VR pointer rays.
            var go = new GameObject("TrackedCutoutHUDCanvas", typeof(RectTransform), typeof(Canvas));
            go.layer = gameObject.layer;

            hudRoot = go.transform;
            hudRoot.SetParent(transform, false);
            hudRoot.localScale = Vector3.one / MetersToCanvasUnits;

            canvasRect = (RectTransform)hudRoot;
            canvasRect.sizeDelta = new Vector2(1000f, 1000f);

            var canvas = go.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.sortingOrder = 50;
        }

        private void HideAllSlots()
        {
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i].rootObject != null && pool[i].rootObject.activeSelf)
                    pool[i].rootObject.SetActive(false);
            }
        }

        private void CreateProceduralSprites()
        {
            generatedArrowTex = BuildArrowTexture(64);
            generatedArrowSprite = Sprite.Create(
                generatedArrowTex,
                new Rect(0, 0, generatedArrowTex.width, generatedArrowTex.height),
                new Vector2(0.5f, 0.5f),
                64f);

            generatedFrozenTex = BuildFrozenTexture(64);
            generatedFrozenSprite = Sprite.Create(
                generatedFrozenTex,
                new Rect(0, 0, generatedFrozenTex.width, generatedFrozenTex.height),
                new Vector2(0.5f, 0.5f),
                64f);
        }

        /// <summary>Generates an anti-aliased upward-pointing chevron sprite.</summary>
        private static Texture2D BuildArrowTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            var pixels = new Color32[size * size];
            Vector2 tip = new(0f, 0.75f);
            Vector2 notch = new(0f, -0.20f);
            Vector2 nOuter = new Vector2(1.30f, 0.65f).normalized;
            Vector2 nInner = new Vector2(-0.35f, -0.65f).normalized;

            for (int y = 0; y < size; y++)
            {
                float v = ((y + 0.5f) / size) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float u = ((x + 0.5f) / size) * 2f - 1f;
                    Vector2 p = new(Mathf.Abs(u), v);

                    float dOuter = Vector2.Dot(p - tip, nOuter);
                    float dInner = Vector2.Dot(p - notch, nInner);
                    float d = Mathf.Max(dOuter, dInner);

                    float alpha = Mathf.Clamp01(0.5f - d / 0.06f);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        /// <summary>Generates an anti-aliased pause-ring sprite for frozen cutouts.</summary>
        private static Texture2D BuildFrozenTexture(int size)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                float v = ((y + 0.5f) / size) * 2f - 1f;
                for (int x = 0; x < size; x++)
                {
                    float u = ((x + 0.5f) / size) * 2f - 1f;

                    float r = Mathf.Sqrt(u * u + v * v);
                    float dRing = Mathf.Abs(r - 0.78f) - 0.10f;

                    float dBarX = Mathf.Abs(Mathf.Abs(u) - 0.22f) - 0.095f;
                    float dBarY = Mathf.Abs(v) - 0.34f;
                    float dBars = Mathf.Max(dBarX, dBarY);

                    float d = Mathf.Min(dRing, dBars);
                    float alpha = Mathf.Clamp01(0.5f - d / 0.06f);
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }
    }
}
