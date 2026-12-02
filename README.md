# PICO 4 Mixed Reality Cutouts

> **Documentation & Guides**
> *  **[Technical Documentation](./Docs/TECHNICAL_DOCUMENTATION.md)** — Project configuration, XR setup, rendering pipeline, scripts, and modular prefab architecture.
> *  **[Contributing & Team Workflow Guide](./Docs/CONTRIBUTING.md)** — Git branching strategy, Unity scene/prefab rules, and pre-commit checklist.

---

## Overview

**PICO 4 Mixed Reality Cutouts** is a Mixed Reality (MR) application built with **Unity (URP)** and **OpenXR** for the **PICO 4** standalone headset. The goal of the project is to let users stay immersed in a virtual environment while selectively bringing essential parts of the physical world (such as doors, windows, whiteboards, desks, or keyboards) into view through interactive **Passthrough cutouts**.

## Current Features (Level 1)

* **Dynamic Virtual Room:** Automatically generates a virtual room aligned with the headset's Play Boundary at runtime.
* **Wall Transparency Toggle:** A floating World-Space VR menu allows users to smoothly switch between opaque (`Normal VR`) and semi-transparent (`Transparent`) walls to align cutouts accurately with real-world objects.
* **Interactive 2D Cutouts:** Point and drag with the right controller's Trigger to draw live rectangular previews and create `UnderlayHole` Passthrough windows directly on virtual walls.
* **Modular Prefab Architecture:** Core systems (`XR_Rig`, `RoomEnvironment`, `Cutout2D_Tool`, and `VRMenuBar`) are decoupled into independent prefabs with runtime auto-binding for conflict-free team development.

## Tech Stack

* **Engine:** Unity (Universal Render Pipeline – URP)
* **Target Hardware:** PICO 4 (Android Standalone)
* **XR Frameworks:** OpenXR Plugin, PICO OpenXR SDK, AR Foundation, XR Interaction Toolkit (XRI), Unity Input System

## Getting Started

1. Clone this repository and open it using the **exact same Unity Editor version** used by the team.
2. Verify that the active build target in **Build Settings / Build Profiles** is set to **Android**.
3. Open `Assets/_Project/Scenes/MainScene.unity` to inspect the integrated scene, or use your personal scene inside `Assets/_Project/Scenes/Dev/` for development.
4. Connect your **PICO 4** headset via USB and build & run the APK.

For detailed technical setup and team Git rules, please refer to the [Technical Documentation](./TECHNICAL_DOCUMENTATION.md) and [Contributing Guide](./CONTRIBUTING.md).