using System;
using PoARtal.Cutouts.Tracking;
using UnityEngine;

// A provider creates a separate preview. Never modify the original before commit.
// Callbacks must run on Unity's main thread. Discard must remove the preview only.
public interface ICutoutPreviewProvider
{
    void BeginPreview(SelectableCutout target, Action<Action, Action> ready,
        Action<string> failed, System.Threading.CancellationToken cancellation);
}

[DefaultExecutionOrder(9000)]
[DisallowMultipleComponent]
public sealed class RefinementMenu : MonoBehaviour
{
    [SerializeField] CutoutSelectionManager selectionManager;
    [SerializeField] VRMenuButton deleteButton, resizeButton, refineButton;
    [SerializeField] VRMenuButton confirmButton, rejectButton;
    [Tooltip("Optional until a live geometry provider implements ICutoutPreviewProvider.")]
    [SerializeField] AIRefinementProvider previewProvider;
    [SerializeField] GameObject processingLabel;
    [SerializeField] GameObject unavailableLabel;
    [SerializeField] float timeoutSeconds = 30f;

    SelectableCutout target;
    TrackedCutout pausedTracked;
    System.Threading.CancellationTokenSource request;
    Action commit, discard;
    float deadline;
    bool bound;

    TMPro.TextMeshProUGUI label;
    TMPro.TMP_Text rejectText;
    string rejectCaption;
    TMPro.TMP_Text acceptText;
    string originalCaption;
    bool pickButton;
    string failure = "Retry";
    static string Explain(string message)
    {
        if (message.StartsWith("Retake") || message.StartsWith("Retry:")) return message;
        if (message.Contains("Motion") || message.Contains("still")) return "Hold still";
        if (message.Contains("view") || message.Contains("distance")) return "Step back";
        if (message.Contains("permission")) return "Allow camera";
        if (message.Contains("overlap")) return "No overlap";
        if (message.Contains("moved")) return "Box moved";
        if (message.Contains("mask") || message.Contains("Mask")) return "Retry mask";
        return message.Length > 30 ? message.Substring(0, 30) : message;
    }
    void PickButton(bool picking)
    {
        if (pickButton == picking) return;
        pickButton = picking;
        if (acceptText) acceptText.text = picking ? (previewProvider.CornerMode ? "Undo" : "Use mask") : originalCaption;
        Show(confirmButton, picking || commit != null);
        if (bound && isActiveAndEnabled) StartCoroutine(FitAfterLayout());
    }
    float hideAt;

    UnityEngine.UI.RawImage panel;
    void SetupStatus()
    {
        if (label) return;
        var go = new GameObject("AI status", typeof(RectTransform), typeof(CanvasRenderer),
            typeof(TMPro.TextMeshProUGUI), typeof(UnityEngine.UI.LayoutElement));
        go.transform.SetParent(refineButton.transform.parent, false);
        go.transform.SetSiblingIndex(rejectButton.transform.GetSiblingIndex());
        go.GetComponent<UnityEngine.UI.LayoutElement>().preferredHeight = 52;
        label = go.GetComponent<TMPro.TextMeshProUGUI>();
        acceptText = confirmButton.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (acceptText) originalCaption = acceptText.text;
        rejectText = rejectButton.GetComponentInChildren<TMPro.TMP_Text>(true);
        if (rejectText) rejectCaption = rejectText.text;
        if (rejectText && rejectText.font) label.font = rejectText.font;
        label.alignment = TMPro.TextAlignmentOptions.Center;
        label.color = Color.white;
        label.raycastTarget = false;
        label.enableAutoSizing = true;
        label.fontSizeMin = 7;
        label.fontSizeMax = 15;
        go.SetActive(false);
        var debugObject = new GameObject("AI camera crop", typeof(RectTransform), typeof(CanvasRenderer),
            typeof(UnityEngine.UI.RawImage), typeof(UnityEngine.UI.LayoutElement));
        debugObject.layer = refineButton.gameObject.layer;
        debugObject.transform.SetParent(refineButton.transform.parent, false);
        debugObject.GetComponent<UnityEngine.UI.LayoutElement>().ignoreLayout = true;
        panel = debugObject.GetComponent<UnityEngine.UI.RawImage>();
        panel.raycastTarget = false;
        var rect = (RectTransform)debugObject.transform;
        rect.anchorMin = rect.anchorMax = new Vector2(1, .5f);
        rect.pivot = new Vector2(0, .5f);
        rect.anchoredPosition = new Vector2(10, 0);
        rect.sizeDelta = new Vector2(310, 310);
        var marker = new GameObject("Aim", typeof(RectTransform), typeof(CanvasRenderer), typeof(UnityEngine.UI.Image));
        marker.layer = debugObject.layer;
        marker.transform.SetParent(rect, false);
        cursor = marker.GetComponent<UnityEngine.UI.Image>();
        cursor.raycastTarget = false;
        cursor.rectTransform.sizeDelta = new Vector2(7, 7);
        cursor.enabled = false;
        debugObject.SetActive(false);
    }

    void OnEnable()
    {
        if (!selectionManager) selectionManager = FindFirstObjectByType<CutoutSelectionManager>();
        if (!selectionManager || !deleteButton || !resizeButton || !refineButton ||
            !confirmButton || !rejectButton)
        {
            Debug.LogError("[PoARtalAI] Assign the selection manager and all five menu buttons.", this);
            return;
        }
        SetupStatus();
        bound = true;
        selectionManager.OnSelectionChanged += SelectionChanged;
        refineButton.onClick.AddListener(RefineSelectedCutout);
        confirmButton.onClick.AddListener(Confirm);
        rejectButton.onClick.AddListener(Reject);
        Refresh();
    }

    void OnDisable()
    {
        if (!bound) return;
        bound = false;
        if (selectionManager) selectionManager.OnSelectionChanged -= SelectionChanged;
        if (refineButton) refineButton.onClick.RemoveListener(RefineSelectedCutout);
        if (confirmButton) confirmButton.onClick.RemoveListener(Confirm);
        if (rejectButton) rejectButton.onClick.RemoveListener(Reject);
        Finish(false);
    }

    void SelectionChanged(SelectableCutout selected)
    {
        Finish(false);
        if (previewProvider) previewProvider.Mark(selected, selectionManager.transform);
    }

    public void RefineSelectedCutout()
    {
        if (!bound || request != null || !selectionManager || !selectionManager.SelectedCutout) return;
        var provider = previewProvider as ICutoutPreviewProvider;
        if (!previewProvider || provider == null)
        {
            Debug.LogWarning("[PoARtalAI] No preview provider connected. Original unchanged.", this);
            Refresh(true);
            return;
        }
        failure = "Retry";
        target = selectionManager.SelectedCutout;
        var job = new System.Threading.CancellationTokenSource();
        request = job;
        deadline = Time.unscaledTime + Mathf.Max(60f, timeoutSeconds);
        Refresh();
        try
        {
            if (target.TryGetComponent<TrackedCutout>(out var tracked))
            {
                pausedTracked = tracked;
                tracked.Pause("AIRefine");
            }
            photoSerial = previewProvider.PhotoSerial;
            AnchorPhoto();
            previewProvider.DisplayOnPlane = anchored && direct;
            provider.BeginPreview(target, (apply, remove) =>
            {
                if (request != job || commit != null)
                {
                    remove?.Invoke();
                    return;
                }
                discard = remove;
                if (apply == null || remove == null || !IsCurrent())
                {
                    Finish(false, true);
                    return;
                }
                if (target.VolumeTool && anchored && Camera.main)
                {
                    var h = Camera.main.transform;
                    SideMenu(h);
                }
                commit = apply;
                Refresh();
            }, message =>
            {
                if (request != job) return;
                failure = Explain(message);
                Debug.LogWarning("[PoARtalAI] " + message, this);
                Finish(false, true);
            }, job.Token);
        }
        catch (Exception ex)
        {
            Debug.LogException(ex, this);
            if (request == job) Finish(false, true);
        }
    }

    bool IsCurrent() => target && target.isActiveAndEnabled && selectionManager &&
        selectionManager.SelectedCutout == target && target.IsSelected;

    [Header("Selection view")]
    [SerializeField] bool onCutout2D = true;
    [SerializeField, Range(.28f, .50f)] float photoWidth = .34f;
    [SerializeField, Range(.45f, .85f)] float photoDistance = .50f;
    [SerializeField, Range(1.5f, 4f)] float magnification = 2.5f;
    [SerializeField] bool photoOnRight = false;
    [SerializeField] bool switchWithLeftStick = true;
    int photoSerial;
    bool anchored, direct, zoomed;
    Vector3 fixedMenu, fixedPhoto, savedPosition, savedScale;
    Quaternion menuRotation, photoRotation, savedRotation;
    Vector2 dimensions;
    static readonly Rect FullPhoto = new Rect(0, 0, 1, 1);

    [Header("V14 side panel")]
    [SerializeField, Range(.65f, 1.35f)] float panelDistance3D = .90f;
    [SerializeField, Range(.32f, .60f)] float panelWidth3D = .42f;

    // Project every box corner onto the panel plane to reserve space beside it.
    float SideClearance(Transform h, Vector3 forward, Vector3 right, float distance)
    {
        float extent = .12f * distance;
        for (int i = 0; i < 8; i++)
        {
            var local = new Vector3((i & 1) - .5f, ((i >> 1) & 1) - .5f, ((i >> 2) & 1) - .5f);
            var ray = target.transform.TransformPoint(local) - h.position;
            float depth = Vector3.Dot(ray, forward);
            if (depth > .04f) extent = Mathf.Max(extent, (photoOnRight ? 1 : -1) * distance * Vector3.Dot(ray, right) / depth);
        }
        return Mathf.Min(extent, .46f * distance) + .055f;
    }
    void SideMenu(Transform h)
    {
        var f = (target.transform.position - h.position).normalized;
        if (f.sqrMagnitude < .5f || Vector3.Dot(h.forward, f) < .75f) f = h.forward;
        var r = Vector3.ProjectOnPlane(h.right, f).normalized;
        float d = panelDistance3D;
        fixedMenu = h.position + f * d + r * ((SideClearance(h, f, r, d) + .12f) * (photoOnRight ? 1 : -1));
        menuRotation = Quaternion.LookRotation(fixedMenu - h.position, h.up);
    }
    void AnchorPhoto()
    {
        if (!Camera.main || !target || !panel) return;
        var head = Camera.main.transform;
        var t = target.transform;
        savedPosition = transform.position;
        savedRotation = transform.rotation;
        savedScale = transform.localScale;
        fixedMenu = savedPosition;
        menuRotation = savedRotation;
        direct = onCutout2D && !target.VolumeTool;
        var rt = (RectTransform)panel.transform;
        rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(.5f, .5f);
        if (direct)
        {
            // Offset just the photo towards the viewer to avoid depth fighting.
            photoRotation = t.rotation;
            Vector3 normal = t.forward;
            if (Vector3.Dot(head.position - t.position, normal) < 0) normal = -normal;
            fixedPhoto = t.position + normal * .001f;
            dimensions = new Vector2(t.TransformVector(Vector3.right).magnitude,
                t.TransformVector(Vector3.up).magnitude);
        }
        else
        {
            Vector3 forward = (t.position - head.position).normalized;
            if (forward.sqrMagnitude < .5f) forward = head.forward;

            float distance = target.VolumeTool ? panelDistance3D : Mathf.Clamp(photoDistance, .45f, .85f);
            float width = target.VolumeTool ? panelWidth3D : Mathf.Clamp(photoWidth, .28f, .50f);
            float sideOffset = (width * .5f + (target.VolumeTool ? .072f : .11f)) * (photoOnRight ? -1f : 1f);

            Vector3 right = Vector3.ProjectOnPlane(head.right, forward).normalized;
            if (right.sqrMagnitude < .5f) right = head.right;

            if (target.VolumeTool) sideOffset = (width * .5f + SideClearance(head, forward, right, distance)) * (photoOnRight ? -1 : 1);
            fixedPhoto = head.position
                + forward * distance
                - right * sideOffset;

            photoRotation = Quaternion.LookRotation(
                fixedPhoto - head.position,
                Vector3.up
            );

            dimensions = Vector2.one * width;

            fixedMenu = fixedPhoto
                - (photoRotation * Vector3.right)
                * ((width * 0.5f + (target.VolumeTool ? .115f : .09f)) * (photoOnRight ? -1f : 1f));

            menuRotation = photoRotation;
            var bar = refineButton.transform.parent as RectTransform;
            if (bar && bar.rect.width > 1)
            {
                float widthNow = bar.TransformVector(Vector3.right * bar.rect.width).magnitude;
                if (widthNow > .0001f) transform.localScale = savedScale * ((target.VolumeTool ? .195f : .15f) / widthNow);
            }
        }
        anchored = true;
        zoomed = false;
        panel.uvRect = FullPhoto;
        PlacePhoto();
    }

    void PlacePhoto()
    {
        if (!anchored || !panel) return;
        transform.SetPositionAndRotation(fixedMenu, menuRotation);
        var rt = (RectTransform)panel.transform;
        rt.SetPositionAndRotation(fixedPhoto, photoRotation);
        var parent = rt.parent;
        float unit = Mathf.Max(dimensions.x, dimensions.y) / 600f;
        rt.sizeDelta = dimensions / unit;
        float x = parent.TransformVector(rt.localRotation * Vector3.right).magnitude;
        float y = parent.TransformVector(rt.localRotation * Vector3.up).magnitude;
        rt.localScale = new Vector3(unit / Mathf.Max(x, .000001f), unit / Mathf.Max(y, .000001f), 1);
        cursor.rectTransform.sizeDelta = Vector2.one * 6;
    }

    void LateUpdate()
    {
        if (anchored && !direct && previewProvider && (previewProvider.Guiding || (previewProvider.SimpleDual && !previewProvider.Diagnostic && commit == null)) && target && Camera.main)
        {
            var h = Camera.main.transform;
            SideMenu(h);
        }
        PlacePhoto();
    }

    void Unanchor()
    {
        if (!anchored) return;
        anchored = false;
        transform.localScale = savedScale;
        transform.SetPositionAndRotation(savedPosition, savedRotation);
        if (panel) panel.gameObject.SetActive(false);
    }


    UnityEngine.UI.Image cursor;
    bool down, methodReady;
    void Aim()
    {
        cursor.enabled = false;
        var device = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.RightHand);
        var other = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
        device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxisClick, out bool stick);
        other.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton, out bool trigger);
        bool clicked = (stick || trigger) && !down;
        down = stick || trigger;
        other.TryGetFeatureValue(UnityEngine.XR.CommonUsages.gripButton, out bool grip);
        if (!grip && zoomed) { zoomed = false; panel.uvRect = FullPhoto; }
        if (!previewProvider.Picking || !panel.gameObject.activeInHierarchy) return;
        if (!direct && switchWithLeftStick &&
            other.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 axis) &&
            Mathf.Abs(axis.x) > .8f && (axis.x > 0) != photoOnRight)
        {
            photoOnRight = axis.x > 0;
            Unanchor(); AnchorPhoto(); panel.gameObject.SetActive(true);
            return;
        }
        deadline = Time.unscaledTime + Mathf.Max(60f, timeoutSeconds);
        var rt = (RectTransform)panel.transform;
        var t = selectionManager.transform;
        var ray = new Ray(t.position, t.forward);
        var plane = new Plane(rt.forward, rt.position);
        if (!plane.Raycast(ray, out float d)) return;
        Vector2 point = rt.InverseTransformPoint(ray.GetPoint(d));
        if (!rt.rect.Contains(point)) return;
        Vector2 uv = Rect.PointToNormalized(rt.rect, point);
        if (grip && !zoomed)
        {
            float span = 1f / Mathf.Clamp(magnification, 1.5f, 4f);
            panel.uvRect = new Rect(uv.x * (1 - span), uv.y * (1 - span), span, span);
            zoomed = true;
        }
        Rect region = panel.uvRect;
        uv = new Vector2(region.x + uv.x * region.width, 1 - (region.y + uv.y * region.height));
        if (direct)
        {
            if (!previewProvider.PlaneToCrop(uv, out var mapped)) return;
            uv = mapped;
        }
        cursor.enabled = true;
        cursor.rectTransform.anchoredPosition = point - rt.rect.center;
        cursor.color = Color.yellow;
        if (!clicked) return;
        Debug.Log("[PoARtalAI] Manual click " + uv);
        previewProvider.Choose(uv);
        cursor.enabled = false;
    }

    bool tuneReady;
    void Update()
    {
        if (panel && previewProvider)
        {
            if (request != null && target && anchored && photoSerial != previewProvider.PhotoSerial)
            {
                photoSerial = previewProvider.PhotoSerial;
                Unanchor();
                AnchorPhoto();
            }
            if (request != null && (previewProvider.Moving || previewProvider.Guiding))
                deadline = Time.unscaledTime + Mathf.Max(60f, timeoutSeconds);
            panel.texture = previewProvider.Diagnostic;
            bool show = panel.texture && request != null && commit == null && !previewProvider.Moving;
            if (show && !panel.gameObject.activeSelf && previewProvider.SimpleDual && anchored)
            {
                Unanchor(); AnchorPhoto();
            }
            if (panel.gameObject.activeSelf != show) panel.gameObject.SetActive(show);
        }
        if (request == null)
        {
            if (label && label.gameObject.activeSelf && Time.unscaledTime >= hideAt) Refresh();
            return;
        }
        if (commit == null && label && previewProvider)
            label.text = previewProvider.SimpleDual ? previewProvider.Stage : previewProvider.Stage + new string('.', 1 + (int)(Time.unscaledTime * 3) % 3);
        bool early = commit == null && previewProvider && previewProvider.CanPreview;
        bool retry = commit == null && previewProvider && (previewProvider.WaitingForRetry || previewProvider.CanRetakePhoto);
        PickButton(retry || early || (commit == null && previewProvider && previewProvider.Picking && (previewProvider.CornerMode ? previewProvider.PickCount > 0 : previewProvider.CanUseMask)));
        if (commit == null && previewProvider && previewProvider.SimpleDual && previewProvider.Picking && previewProvider.CanUseMask)
        {
            if (previewProvider.ChoosingMethod)
            {
                var left = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
                if (left.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 axis))
                {
                    if (axis.magnitude < .32f) methodReady = true;
                    if (methodReady && Mathf.Abs(axis.y) > .75f && Mathf.Abs(axis.x) < .55f)
                    {
                        methodReady = false;
                        previewProvider.CycleMethod(axis.y > 0 ? 1 : -1);
                    }
                }
            }
            if (label) label.text = previewProvider.ReviewText;
            if (acceptText) acceptText.text = "Use mask";
        }
        else methodReady = false;
        if (retry && acceptText) acceptText.text = previewProvider.CanRetakePhoto ? "Retake" : "Retry";
        if (early && acceptText) acceptText.text = previewProvider.CanRound ? "Round" : "Preview";
        if (label && commit == null && previewProvider && (early || previewProvider.Guiding)) label.text = previewProvider.Stage;
        if (commit == null && previewProvider && previewProvider.DualChoice && label)
            label.text = previewProvider.Stage + (previewProvider.DualActive ? "\nL grip: Multi" : "\nL grip: Dual");
        if (commit != null && previewProvider && previewProvider.Tune != null)
        {
            var pad = UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
            if (pad.TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 a))
            {
                if (a.magnitude < .3f) tuneReady = true;
                if (tuneReady && a.magnitude > .72f)
                {
                    tuneReady = false;
                    previewProvider.Tune(Mathf.Abs(a.x) > Mathf.Abs(a.y) ? new Vector2(Mathf.Sign(a.x) * .02f, 0) : new Vector2(0, Mathf.Sign(a.y) * .02f));
                }
            }
            if (label) label.text = previewProvider.PreviewNote;
        }
        else tuneReady = false;
        if (previewProvider && previewProvider.Moving && panel) { zoomed = false; panel.uvRect = FullPhoto; }
        if (selectionManager && previewProvider && panel && cursor) Aim();
        if (!IsCurrent()) Finish(false);
        else if (commit == null && Time.unscaledTime >= deadline)
        {
            failure = "Timed out";
            Debug.LogWarning("[PoARtalAI] Preview timed out.", this);
            Finish(false, true);
        }
    }

    public void Confirm()
    {
        if (request != null && commit == null && previewProvider && (previewProvider.WaitingForRetry || previewProvider.CanRetakePhoto))
        {
            previewProvider.RetryView();
            PickButton(false);
            return;
        }
        if (request != null && commit == null && previewProvider && previewProvider.CanPreview)
        {
            previewProvider.PreviewNow(); return;
        }
        if (request != null && commit == null && previewProvider && previewProvider.Picking)
        {
            if (previewProvider.CornerMode) previewProvider.UndoPoint();
            else previewProvider.AcceptMask();
            PickButton(false);
            return;
        }
        if (commit != null) Finish(IsCurrent());
    }

    public void Reject() => Finish(false);

    void Finish(bool accept, bool failed = false)
    {
        var job = request;
        var apply = commit;
        var remove = discard;
        var paused = pausedTracked;
        pausedTracked = null;
        Unanchor();
        request = null;
        commit = discard = null;
        target = null;
        try
        {
            if (accept) apply?.Invoke();
        }
        catch (Exception ex) { failed = true; Debug.LogException(ex, this); }
        finally
        {
            try { job?.Cancel(); }
            catch (Exception ex) { Debug.LogException(ex, this); }
            job?.Dispose();
            try { remove?.Invoke(); }
            catch (Exception ex) { Debug.LogException(ex, this); }
            if (paused) paused.Resume("AIRefine");
            Refresh(failed);
        }
    }

    void Refresh(bool failed = false)
    {

        if (cursor) cursor.enabled = false;

        PickButton(false);
        bool busy = request != null;
        if ((!busy || commit != null) && panel) panel.gameObject.SetActive(false);
        bool waiting = busy && commit == null;
        bool simple = busy && previewProvider && previewProvider.SimpleDual;
        if (rejectText) rejectText.text = waiting || simple ? "Cancel" : rejectCaption;
        if (acceptText) acceptText.text = simple && commit != null ? "Confirm" : originalCaption;
        if (label)
        {
            bool note = commit != null && previewProvider && !string.IsNullOrEmpty(previewProvider.PreviewNote);
            label.gameObject.SetActive(bound && (waiting || failed || note));
            label.text = failed ? failure : note ? previewProvider.PreviewNote : "Processing...";
            hideAt = Time.unscaledTime + 3f;
        }
        Show(deleteButton, !busy && !failed);
        Show(resizeButton, !busy && !failed);
        Show(refineButton, bound && !busy);
        Show(confirmButton, busy && commit != null);
        Show(rejectButton, busy);
        if (processingLabel) processingLabel.SetActive(false);
        if (unavailableLabel) unavailableLabel.SetActive(false);
        if (bound && isActiveAndEnabled) StartCoroutine(FitAfterLayout());
    }

    static void Show(VRMenuButton button, bool visible)
    {
        if (button) button.gameObject.SetActive(visible);
    }

    System.Collections.IEnumerator FitAfterLayout()
    {
        yield return null;
        Canvas.ForceUpdateCanvases();
        foreach (var b in new[] { deleteButton, resizeButton, refineButton, confirmButton, rejectButton })
            if (b && b.gameObject.activeInHierarchy) b.FitColliderToRect();
    }
}
