# Contributing & Team Workflow Guide

This document defines the workflow, Unity conventions, and Git rules for the 3-person team developing **PICO 4 Mixed Reality Cutouts**. Following these guidelines prevents merge conflicts on Unity assets, keeps the main branch stable, and enables smooth parallel development.

---

## 1. Prerequisites & Environment Synchronization

* **Identical Unity Editor Version:** All team members must use the exact same Unity Editor version (down to the patch number) to prevent unintended diffs in scene files and `ProjectSettings`.
* **Packages & SDK:** The **PICO OpenXR SDK** and all other dependencies are managed through `Packages/manifest.json`. Never add packages referencing local paths outside the repository (e.g., `C:/Users/...`).
* **Changes to `ProjectSettings` and `Packages`:** Adding new packages or modifying XR, Player, or URP settings must be coordinated with the team beforehand and committed by **one person** in a dedicated commit.

---

## 2. Unity Workflow Rules (Preventing Merge Conflicts)

The most common source of merge conflicts in Unity projects is simultaneous editing of shared `.unity` scene files and `.prefab` assets. Follow these rules to keep conflicts near zero:

### A. Working with Scenes (`MainScene` vs. `Dev Scenes`)
* **Personal Development Scene (`Assets/_Project/Scenes/Dev/Dev_<Name>.unity`):** Each team member maintains their own dedicated development scene for prototyping, testing, and feature implementation.
* **Main Scene (`MainScene.unity`) Rule:**
  * At most **one person** at a time (after coordinating in team chat) may edit and save `MainScene.unity`.
  * Do not apply direct property overrides to objects inside `MainScene.unity`. The main scene should only contain clean prefab instances; all persistent changes belong inside the respective `.prefab` files.

### B. Managing Prefabs & Preventing Unintended Changes
| Task Type | Correct Approach in Unity | Impact on `MainScene` & Team |
| :--- | :--- | :--- |
| **Official update to a prefab you own** | Double-click the `.prefab` in the `Project` window and edit it in **Prefab Mode** | Only that `.prefab` file changes; `MainScene.unity` remains untouched. |
| **Quick test in your `Dev_Scene`** | Modify fields in the Inspector (local Override) **without clicking `Apply All`** | Saved only inside your `Dev_Scene`; zero impact on the rest of the team. |
| **Major or experimental structural changes** | Right-click the prefab and select **`Create / Prefab Variant`** (or use `Prefab / Unpack` in `Dev_Scene`) | The original prefab and `MainScene` remain completely safe and untouched. |

### C. Folder Structure & `.meta` Files
* Place all custom assets strictly inside their corresponding subdirectories under `Assets/_Project/` (`Scripts`, `Prefabs`, `Materials`, `Art`, `Scenes`).
* **Always move, rename, or delete files inside the Unity `Project` window** (never via Windows Explorer or Finder). This preserves `.meta` files and prevents `Missing Script` errors.

### D. Prefab Independence (Auto-Bind)
* Avoid assigning direct cross-prefab references in the scene Inspector, as those links are stored as Scene Overrides inside `.unity` files.
* Connect decoupled systems (e.g., linking the menu to the room or cutout tool) using runtime lookup in `Start()` (such as `FindFirstObjectByType`) or C# events so every prefab works out of the box in any scene.

---

## 3. Git Workflow & Branching Strategy

### Branching Model
* **`main`:** The stable, demo-ready branch. It must always compile cleanly and build for the **PICO 4** headset. **Direct pushes to `main` are prohibited** (enforced via Branch Protection).
* **`feature/<short-name>`:** Used for new features (e.g., `feature/level2-3d-cutout`, `feature/room-calibration`, `feature/vr-room-design`).
* **`fix/<short-name>`:** Used for targeted bug fixes (e.g., `fix/menu-raycast-offset`).

### Standard Task Lifecycle
1. **Pull the latest `main` and create a new branch:**
   ```bash
   git checkout main
   git pull origin main
   git checkout -b feature/your-feature-name
   ```
2. **Sync daily:** At the start of each work session (or after a teammate's PR is merged), pull the latest `main` into your branch to avoid large divergence:
   ```bash
   git pull origin main
   ```
3. **Commit small, clear changes:** Make focused commits with descriptive messages (e.g., `Add 3D box preview for Level 2 cutout`) rather than one massive commit at the end of the week.
4. **Open a Pull Request (PR):** Once tested, push your branch (`git push -u origin feature/your-feature-name`) and open a **Pull Request** targeting `main` on GitHub.
5. **Code Review & Merge:** At least **one other team member** must review the PR (especially the `Files changed` tab) and **Approve** it before merging into `main`.

---

## 4. Pre-Commit & Pull Request Checklist

Before pushing your branch or requesting a merge, verify the following:

* [ ] I ran `git status` and confirmed there are no unintended changes to `MainScene.unity`, `ProjectSettings`, or prefabs owned by other teammates.
* [ ] If a shared file was modified accidentally, I reverted it to the clean `main` version before pushing:
  ```bash
  git checkout origin/main -- path/to/file
  ```
* [ ] The project compiles cleanly with no new red errors in the Unity `Console` *(Note: `DllNotFoundException: openxr_pico` during Windows Editor Play Mode is expected since the Android native library is not present on PC)*.
* [ ] The new feature has been built and tested on the **PICO 4** headset (or the PR description explicitly states it was only tested in the Editor).
* [ ] Temporary files, unused test scripts, and leftover debug objects have been removed.