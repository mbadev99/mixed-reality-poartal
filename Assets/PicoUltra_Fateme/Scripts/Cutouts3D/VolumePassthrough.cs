using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using InputDevice = UnityEngine.XR.InputDevice;
using CommonUsages = UnityEngine.XR.CommonUsages;

namespace PoARtal.Fateme
{
    public sealed class VolumePassthrough : MonoBehaviour
    {
        [SerializeField] private RoomCalibrator calibrator;
        [SerializeField] private Material underlayHole;
        [SerializeField] private Shader guideShader;
        [SerializeField] private PortalDrawer pointer;
        [SerializeField] private InputActionReference triggerAction;

        private VRMenuManager menu;
        private CutoutSelectionManager selection;
        private VolumePreview preview;
        private VolumeCutoutTool tool;
        private Transform volumes;
        private bool calibrated, inTool, restoreSelection, restoreView;
        private bool waitForRelease, lastTrigger, lastA, lastB;
        private InputDevice hand;
        private float deleteTime;

        private void OnEnable()
        {
            menu = FindFirstObjectByType<VRMenuManager>();
            if (!menu || !calibrator || !pointer || !triggerAction || triggerAction.action == null ||
                !underlayHole || !underlayHole.shader.isSupported || !guideShader || !guideShader.isSupported)
            {
                Debug.LogError("[Ultra] Check calibration, right pointer, trigger, menu and shaders.", this);
                enabled = false;
                return;
            }
            selection = pointer.GetComponent<CutoutSelectionManager>();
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
            Leave();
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
            if (!calibrated || calibrator.IsCalibrating || selected != VRMenuManager.CutoutTool.ThreeD)
            {
                Leave();
                return;
            }
            if (inTool) return;
            inTool = true;
            waitForRelease = true;
            restoreSelection = selection && selection.enabled;
            var resize = pointer.GetComponent<CutoutResizeController>();
            if (resize && resize.IsResizing) resize.EndResize();
            if (restoreSelection) selection.enabled = false;
            restoreView = menu.IsTransparentMode;
            SetView(true);
        }

        private void SetView(bool transparent)
        {
            if (menu && menu.IsTransparentMode != transparent) menu.ToggleTransparencyMode();
        }

        private void Leave()
        {
            if (!inTool) return;
            tool.Cancel();
            if (restoreSelection && selection) selection.enabled = true;
            SetView(restoreView);
            deleteTime = 0;
            inTool = false;
        }

        // PortalDrawer owns UI clicks in Update. A menu press must not spawn a draft.
        private static bool OverMenu(Ray ray)
        {
            foreach (var hit in Physics.RaycastAll(ray, 12f, ~0, QueryTriggerInteraction.Collide))
                if (hit.collider.TryGetComponent<VRMenuButton>(out _)) return true;
            return false;
        }

        private void LateUpdate()
        {
            if (calibrator.IsCalibrating)
            {
                if (calibrated)
                {
                    calibrated = false;
                    Leave();
                    volumes.gameObject.SetActive(false);
                }
                return;
            }
            if (!inTool) return;
            if (!hand.isValid) hand = InputDevices.GetDeviceAtXRNode(XRNode.RightHand);
            if (!hand.isValid || (hand.TryGetFeatureValue(CommonUsages.isTracked, out bool tracked) && !tracked))
            {
                deleteTime = 0;
                tool.Release();
                waitForRelease = true;
                return;
            }

            // Read the same trigger as the existing laser. Never enable or disable its action here.
            bool trigger = triggerAction.action.IsPressed();
            hand.TryGetFeatureValue(CommonUsages.primaryButton, out bool a);
            hand.TryGetFeatureValue(CommonUsages.secondaryButton, out bool b);
            hand.TryGetFeatureValue(CommonUsages.primary2DAxis, out Vector2 stick);
            bool grip = (hand.TryGetFeatureValue(CommonUsages.gripButton, out bool g) && g) ||
                (hand.TryGetFeatureValue(CommonUsages.grip, out float value) && value > 0.65f);
            bool pressed = trigger && !lastTrigger, confirm = a && !lastA, cancel = b && !lastB;
            lastTrigger = trigger;
            lastA = a;
            lastB = b;
            if (waitForRelease)
            {
                waitForRelease = trigger || a || b || grip;
                return;
            }

            // The deliberate two-button hold only applies to an existing mask in edit mode.
            deleteTime = tool.Editing && grip && b ? deleteTime + Time.unscaledDeltaTime : 0;
            if (deleteTime > 0)
            {
                if (deleteTime >= 1.2f)
                {
                    tool.DeleteEditing();
                    SetView(restoreView);
                    waitForRelease = true;
                    deleteTime = 0;
                }
                return;
            }
            if (cancel || (confirm && tool.Active))
            {
                if (cancel) tool.Cancel();
                else tool.Confirm(volumes, underlayHole);
                SetView(restoreView);
                waitForRelease = true;
                return;
            }

            var t = pointer.transform;
            var ray = new Ray(t.position, t.forward);
            if (pressed && OverMenu(ray)) return;
            if (!tool.Active)
            {
                if (confirm && !OverMenu(ray) && tool.Edit(volumes, ray))
                {
                    SetView(true);
                    waitForRelease = true;
                }
                else if (pressed)
                {
                    SetView(true);
                    tool.Begin(ray);
                }
                return;
            }
            tool.Manipulate(ray, t.rotation, grip, trigger, pressed, stick.y, Time.unscaledDeltaTime);
        }
    }
}
