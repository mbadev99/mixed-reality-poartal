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
        private bool calibrated, inTool, restoreSelection, restoreView;
        private bool waitForRelease, lastTrigger, lastA, lastB;
        private InputDevice hand;
        [SerializeField] private GameObject editMenuContent;
        private VolumeEditMenu actions;

        private void ResizeSelected()
        {
            if (!inTool || !actions.Target || actions.Target.parent != volumes) return;
            var target = actions.Target;
            actions.Close();
            waitForRelease = true;
            if (tool.BeginEdit(target)) SetView(true);
        }

        private void DeleteSelected()
        {
            if (!inTool || !actions.Target || actions.Target.parent != volumes) return;
            var target = actions.Target;
            actions.Close();
            waitForRelease = true;
            if (tool.BeginEdit(target)) tool.DeleteEditing();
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
            if (!editMenuContent || !menu || !calibrator || !pointer || !triggerAction || triggerAction.action == null ||
                !underlayHole || !underlayHole.shader.isSupported || !guideShader || !guideShader.isSupported)
            {
                Debug.LogError("[Manual3DCutoutTool] Assign the scene calibrator, right pointer and menu or check the prefab assets.", this);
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
                actions = new VolumeEditMenu(transform, editMenuContent, ResizeSelected, DeleteSelected);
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
            actions.Close();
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
                actions.Close();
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

            if (actions.Target) actions.Place(Camera.main?.transform);
            if (cancel && actions.Target)
            {
                actions.Close();
                waitForRelease = true;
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
                if (confirm && !OverMenu(ray))
                {
                    actions.Select(tool.PickVolume(volumes, ray), Camera.main?.transform);
                    waitForRelease = true;
                }
                else if (pressed)
                {
                    if (actions.Target)
                    {
                        actions.Close();
                        waitForRelease = true;
                        return;
                    }
                    SetView(true);
                    tool.Begin(ray);
                }
                return;
            }
            tool.Manipulate(ray, t.rotation, grip, trigger, pressed, stick.y, Time.unscaledDeltaTime);
        }
    }
}
