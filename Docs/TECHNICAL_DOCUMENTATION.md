# Technical Documentation – PICO 4 Mixed Reality Cutouts

This document outlines the project configuration, required packages, scene architecture, and implementation details for the current version (**Level 1**) of the project. In this version, the user is placed inside a virtual room dynamically sized to the headset's Play Boundary, can toggle semi-transparent walls via a floating menu to view the physical environment (Passthrough), and can draw 2D cutouts (portals to the real world) directly onto the walls using the right controller.

---

## 1. Packages, Libraries, and Key Project Settings

### Packages and Libraries
* **Universal Render Pipeline (URP):** Lightweight rendering pipeline optimized for smooth graphics and transparency performance on the PICO 4 standalone Android hardware.
* **XR Plug-in Management & OpenXR Plugin:** Standard runtime infrastructure for managing VR/MR execution and OpenXR feature profiles.
* **PICO OpenXR SDK (`com.unity.xr.openxr.picoxr`):** Official PICO plugin providing native hardware support for the PICO 4 headset, controllers, and the **Passthrough** layer.
* **AR Foundation:** Provides the core mixed reality session lifecycle infrastructure (specifically `AR Session`).
* **XR Interaction Toolkit (XRI) & XR Core Utils:** Manages the `XR Origin (VR)` rig, head/controller tracking, and XR interactions (`Unity.XR.CoreUtils.XROrigin`).
* **Unity Input System:** Handles controller input actions (specifically the right controller's Trigger input for drawing cutouts and clicking UI buttons).
* **TextMeshPro (TMP):** Renders crisp, readable text on the 3D World-Space UI.

### Project and Build Settings
| Category | Applied Configuration | Technical Rationale |
| :--- | :--- | :--- |
| **Build Platform** | Android, with a custom `Product Name` and `Package Name` in `Player Settings` | Produces a standalone APK deployable directly to the PICO 4 headset |
| **OpenXR Features (Android)** | **PICO Support** and **Passthrough** enabled | Enables native PICO rendering and physical camera passthrough access on the headset |
| **OpenXR Features (Windows)** | PICO-specific and Passthrough features disabled | Prevents unnecessary conflicts and redundant errors during Play Mode in the Windows Unity Editor |
| **Main Camera** | `Environment / Background Type` set to `Solid Color` with `Alpha = 0` | Makes the camera background transparent so the underlying Passthrough layer is visible through cutouts and semi-transparent walls |
| **Passthrough Layer** | Only **one** Passthrough component attached to `XR Origin (VR)` with `Projection Surface = Reconstructed` and `Overlay Type = Underlay` | Renders the physical environment behind the virtual scene without requiring a custom mesh, while avoiding duplicate layer conflicts |

---

## 2. Scene Structure and XR Infrastructure

Each core object in `MainScene.unity` serves a specific role in the runtime lifecycle:

* **`XR Interaction Manager`:** The central coordinator for the XR Interaction Toolkit in the scene, managing communication between Interactors and Interactables to keep the XRI pipeline stable.
* **`AR Session`:** Controls the mixed reality session lifecycle and initializes the underlying AR/MR subsystems on the headset so Passthrough and spatial tracking run reliably.
* **`XR Origin (VR)`:** Represents the user's spatial root in the virtual environment, translating headset and controller poses relative to the floor and Play Boundary. Its key child objects include:
  * **`Main Camera`:** Renders the user's view with a transparent background (`Alpha = 0`).
  * **`Left Controller` & `Right Controller`:** Track hand poses along with visual controller models (`PICO 4 R`).
  * **`PortalLaser` (child of `Right Controller`):** Hosts the laser pointer and 2D cutout drawing tool.
  * The single **Passthrough Layer** component resides exclusively on `XR Origin (VR)` (and not on `Main Camera`).
* **`RoomEnvironment`:** Independent container object responsible for procedural virtual room generation and material state management (`BoundaryRoomBuilder`).
* **`VRMenuBar`:** Floating `World-Space Canvas` UI housing the menu background and control buttons.

---

## 3. Rendering Architecture, Materials, and Cutout Mechanism

To simultaneously render the virtual room, semi-transparent walls, and real-world cutouts without depth-sorting artifacts, the rendering pipeline relies on the following material setup:

* **Cutout Material (`UnderlayHole`):** Instead of drawing a visible color onto the cutout quad, this material clears the alpha channel in that region to `0`, punching a clean window through to the `Underlay` Passthrough feed behind the virtual scene.
* **Base Room Materials (Opaque):** Materials such as `Wall_Cream` and `Floor_Mat` remain strictly `Opaque` during normal operation (`Normal VR`), ensuring clean depth buffer writes with no rendering conflict against `UnderlayHole`.
* **Transparent Material Template (`RoomTransparentTemplate`):** A preconfigured `URP/Lit` material with `Surface Type = Transparent` and `Blending Mode = Alpha`. It serves two essential purposes:
  1. Prevents Unity from stripping the transparent URP shader variant (**Shader Stripping**) during Android builds.
  2. Uses a lower **`Sorting Priority`** (e.g., `-10`) than the cutout material so that semi-transparent walls do not cast a hazy tint over active cutouts.
* **Preview Material (`PortalPreview`):** Displays a temporary rectangular outline while the user drags the controller before releasing the Trigger to finalize a cutout.

---

## 4. Systems and Script Implementation

### A. Dynamic Room Generation & Transparency (`BoundaryRoomBuilder.cs`)
* **Boundary-Aligned Generation:** In `Start()`, the script queries the headset's Play Boundary points via `XRInputSubsystem.TryGetBoundaryPoints` and procedurally constructs four walls, a floor, a ceiling, and interior lighting inside a `VirtualRoom` hierarchy. When no boundary is available (such as in the Unity Editor), it gracefully falls back to default room dimensions.
* **Automatic `XR Origin` Alignment:** On startup, the script automatically locates `Unity.XR.CoreUtils.XROrigin` in the scene and parents `VirtualRoom` to it, preserving spatial alignment regardless of scene layout. It also cleans up the generated `VirtualRoom` in `OnDestroy()`.
* **Material Swapping for Transparency (`SetRoomTransparent`):** Rather than keeping walls permanently transparent (which causes rendering artifacts with `UnderlayHole`), toggling transparency smoothly fades and swaps the materials on the walls, floor, ceiling, and any `extraVRRenderers` to runtime clones of `RoomTransparentTemplate` (default `Alpha = 0.25`). Returning to `Normal VR` restores the original opaque materials.

### B. Laser Pointer, Cutout Drawing, and Unified Interaction (`PortalDrawer.cs`)
* **Surface Detection & Cutout Creation:** Attached to `PortalLaser`, this script casts a ray from the right controller and displays a surface cursor on valid room walls. Holding the **Trigger** and dragging diagonally draws a live rectangular preview; releasing the Trigger instantiates a `Quad` using the `UnderlayHole` material aligned flush with the wall surface.
* **Unified Raycast for UI:** The same laser ray handles hover and click interactions with `VRMenuButton` components, eliminating the need for competing ray interactors between drawing and menu controls.
* **Drawing While Transparent:** Cutouts remain visible and drawable while the room is in Transparent mode (`Hide Portals When Transparent` is disabled), allowing users to align new cutouts directly over physical objects before switching back to `Normal VR`.

### C. Floating World-Space Menu (`VRMenuManager.cs` & `VRMenuButton.cs`)
* **Ergonomic Follow Behavior:** Positioned as a `World-Space Canvas` in the lower field of view so it stays unobtrusive during normal use. Whenever the user's horizontal head yaw exceeds `followAngleThreshold`, the menu smoothly repositions in front of them.
* **Mode Toggle Button:** `ModeToggleButton` (built with `UI Button - TMP` and `VRMenuButton`) invokes `ToggleTransparencyMode()` and updates its label and color between `Transparent` and `Normal VR`.
* **Automatic Reference Binding (Auto-Bind):** In `Start()`, `VRMenuManager` automatically resolves `BoundaryRoomBuilder`, `PortalDrawer`, and `Camera.main` via `FindFirstObjectByType` if Inspector references are left unassigned. This keeps the menu prefab decoupled from specific scenes and functional out of the box without manual scene overrides.

---

## 5. Folder Structure and Modular Prefab Architecture

All custom project assets are isolated from third-party packages inside `Assets/_Project`:

```text
Assets/_Project/
├── Art/              # 3D models, textures, and graphic assets
├── Materials/        # Wall_Cream, Floor_Mat, RoomTransparentTemplate, UnderlayHole, PortalPreview
├── Prefabs/
│   ├── Core/         # XR_Rig.prefab
│   ├── Environment/  # RoomEnvironment.prefab
│   ├── Cutouts/      # Cutout2D_Tool.prefab (Nested Prefab)
│   └── UI/           # VRMenuBar.prefab and ModeToggleButton.prefab
├── Scenes/
│   ├── MainScene.unity   # Integrated main scene
│   └── Dev/              # Isolated development/testing scenes
└── Scripts/
    ├── Core/
    ├── Cutouts/          # PortalDrawer.cs
    ├── Environment/      # BoundaryRoomBuilder.cs
    └── UI/               # VRMenuManager.cs, VRMenuButton.cs
```

### Separation into 4 Independent Prefabs
To keep the architecture modular and avoid tight scene-level dependencies, core systems are encapsulated into four standalone prefabs:

1. **`XR_Rig.prefab`:** Contains `XR Origin (VR)`, camera, controllers, and the single Passthrough component.
2. **`Cutout2D_Tool.prefab`:** Configured as a **Nested Prefab** under `Right Controller`, allowing updates to the cutout tool without modifying `XR_Rig.prefab`.
3. **`RoomEnvironment.prefab`:** Contains `BoundaryRoomBuilder` and room settings at `(0, 0, 0)`, dynamically parenting the generated room to `XR Origin` at runtime.
4. **`VRMenuBar.prefab`:** Houses the floating menu bar and the nested `ModeToggleButton` prefab, automatically connecting to the room and cutout systems at runtime via its `Start()` auto-bind logic.