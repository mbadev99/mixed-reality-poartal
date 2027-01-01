using PoARtal.Cutouts.Tracking;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using InputDevice = UnityEngine.XR.InputDevice;
using CommonUsages = UnityEngine.XR.CommonUsages;

namespace PoARtal.Cutouts
{
    public sealed class VolumePassthrough : MonoBehaviour
    {
        [SerializeField] private RoomCalibrator calibrator;
        [SerializeField] private Material underlayHole;
        [SerializeField] private Shader guideShader;
        [SerializeField] private PortalDrawer pointer;
        [SerializeField] private InputActionReference triggerAction;

        [SerializeField] private VRMenuManager menu;
        private CutoutSelectionManager selection;
        private VolumePreview preview;
        private VolumeCutoutTool tool;
        private Transform volumes;
        private CutoutResizeController resize;
        private bool calibrated, waitForRelease, lastTrigger, lastB;
        private InputDevice hand;
        private VRMenuManager.CutoutTool draftTool;

        private static bool IsVolumeTool(VRMenuManager.CutoutTool selected) =>
            selected == VRMenuManager.CutoutTool.ThreeD ||
            selected == VRMenuManager.CutoutTool.Tracking;

        public bool BeginResize(Transform target)
        {
            if (!isActiveAndEnabled || !calibrated || !target || target.parent != volumes || !tool.BeginEdit(target))
                return false;
            if (target.TryGetComponent<TrackedCutout>(out var tracked))
                tracked.Pause("Resize");
            waitForRelease = true;
            return true;
        }

        public void FinishResize(bool confirm)
        {
            if (!tool.Editing) return;
            Transform edited = tool.Selected;
            if (confirm) tool.Confirm(volumes, underlayHole);
            else tool.Cancel();
            if (edited && edited.TryGetComponent<TrackedCutout>(out var tracked))
            {
                if (confirm) tracked.RecalibrateOffset();
                tracked.Resume("Resize");
            }
            waitForRelease = true;
        }

        private void ConfirmDraft()
        {
            selection.ConfirmDraft = null;
            tool.Confirm(volumes, underlayHole);
            if (!tool.Selected) return;
            var selectable = tool.Selected.gameObject.AddComponent<SelectableCutout>();
            selectable.InitializeVolume(pointer.OutlineMaterial, this);

            if (draftTool == VRMenuManager.CutoutTool.Tracking)
            {
                tool.Selected.name += " [Tracked]";
                var tracked = tool.Selected.gameObject.AddComponent<TrackedCutout>();
                if (ObjectTrackerRegistry.Instance != null)
                    ObjectTrackerRegistry.Instance.AttachNearest(tracked);
                else
                    Debug.LogWarning("[Tracking] ObjectTrackerRegistry not found in scene.", tracked);
            }

            waitForRelease = true;
        }

        // Resolve only within this scene. Ambiguous rigs require explicit Inspector references.
        private T UniqueInScene<T>() where T : Component
        {
            T found = null;
            foreach (var root in gameObject.scene.GetRootGameObjects())
                foreach (var candidate in root.GetComponentsInChildren<T>(true))
                {
                    if (candidate is PortalDrawer drawer && !drawer.GetComponent<CutoutSelectionManager>())
                        continue;
                    if (found) return null;
                    found = candidate;
                }
            return found;
        }

        private void ResolveSceneReferences()
        {
            if (!calibrator) calibrator = UniqueInScene<RoomCalibrator>();
            if (!pointer) pointer = UniqueInScene<PortalDrawer>();
            if (!menu) menu = UniqueInScene<VRMenuManager>();
        }

        private void OnEnable()
        {
            ResolveSceneReferences();
            if (!menu || !calibrator || !pointer || !triggerAction || triggerAction.action == null ||
                !underlayHole || !underlayHole.shader.isSupported || !guideShader || !guideShader.isSupported)
            {
                Debug.LogError("[Manual3DCutoutTool] Assign the scene calibrator, right pointer and menu or check the prefab assets.", this);
                enabled = false;
                return;
            }
            selection = pointer.GetComponent<CutoutSelectionManager>();
            resize = pointer.GetComponent<CutoutResizeController>();
            if (!selection || !resize)
            {
                Debug.LogError("3D cutouts require the shared selection and resize components.", this);
                enabled = false;
                return;
            }
            if (preview == null)
            {
                preview = new VolumePreview(transform, guideShader);
                tool = new VolumeCutoutTool(preview);
                volumes = new GameObject("Confirmed Volumes").transform;
                volumes.SetParent(transform, false);
            }
            calibrator.OnCalibrationConfirmed += ConfirmCalibration;
            menu.OnToolChanged += ChangeTool;
            ChangeTool(menu.SelectedTool);
        }

        private void OnDisable()
        {
            if (calibrator) calibrator.OnCalibrationConfirmed -= ConfirmCalibration;
            if (menu) menu.OnToolChanged -= ChangeTool;
            CancelInteraction();
        }

        private void OnDestroy() => preview?.Dispose();

        private void ConfirmCalibration(RoomCalibrationData room)
        {
            calibrated = true;
            volumes.gameObject.SetActive(true);
            ChangeTool(menu.SelectedTool);
        }

        private void ChangeTool(VRMenuManager.CutoutTool selected)
        {
            // Tool choice controls creation only. Existing selections and edits remain valid.
            if (tool.Active && !tool.Editing && selected != draftTool)
                CancelInteraction();
            waitForRelease = true;
        }

        private void CancelInteraction()
        {
            if (tool == null) return;
            if (resize && resize.OwnsVolume(this)) resize.EndResize();
            if (selection)
            {
                selection.ConfirmDraft = null;
                if (selection.SelectedCutout && selection.SelectedCutout.VolumeTool == this)
                    selection.ClearSelection();
            }
            tool.Cancel();
            waitForRelease = true;
        }

        private void LateUpdate()
        {
            if (calibrator.IsCalibrating)
            {
                if (calibrated)
                {
                    calibrated = false;
                    CancelInteraction();
                    volumes.gameObject.SetActive(false);
                }
                return;
            }
            if (!calibrated || !selection.isActiveAndEnabled || !resize.isActiveAndEnabled) return;
            if (resize.IsResizing && !resize.OwnsVolume(this)) return;
            if (!tool.Active && !IsVolumeTool(menu.SelectedTool)) return;
            if (!hand.isValid) hand = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (!hand.isValid || (hand.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && !tracked))
            {
                tool.Release();
                waitForRelease = true;
                return;
            }

            bool trigger = triggerAction.action.IsPressed();
            hand.TryGetFeatureValue(CommonUsages.secondaryButton, out bool b);
            hand.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);
            bool grip = (hand.TryGetFeatureValue(CommonUsages.gripButton, out bool g) && g) ||
                (hand.TryGetFeatureValue(CommonUsages.grip, out float value) && value > 0.65f);
            bool pressed = trigger && !lastTrigger, cancel = b && !lastB;
            lastTrigger = trigger;
            lastB = b;
            if (pointer.ClickedMenuThisFrame) waitForRelease = true;
            if (waitForRelease)
            {
                waitForRelease = trigger || b || grip;
                return;
            }
            if (cancel)
            {
                CancelInteraction();
                return;
            }

            var t = pointer.transform;
            var ray = new Ray(t.position, t.forward);
            if (!tool.Active)
            {
                if (pressed)
                {
                    selection.ClearSelection();
                    draftTool = menu.SelectedTool;
                    tool.Begin(ray);
                    selection.ConfirmDraft = ConfirmDraft;
                }
                return;
            }
            tool.Manipulate(ray, t.rotation, grip, trigger, pressed, stick.y, Time.unscaledDeltaTime);
        }
    }
}
