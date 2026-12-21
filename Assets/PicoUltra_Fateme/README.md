# Manual 3D cutouts

Open Scenes/UltraMainScene.unity in Unity 6000.3.27f1. For a device build, use this scene as the only scene in a local Android build profile. The shared scene list still launches MainScene.

Complete room calibration and choose 3D in the menu. Use the right controller.

- Press Trigger away from the menu to start a red box.
- Hold Grip and move or rotate the controller to place it. Move the stick vertically to adjust distance.
- Aim at a face handle and hold Trigger to resize. Move the controller along the face normal or use the vertical stick.
- Press A to confirm. Press B to cancel. Repeat to add another box.
- Aim at an existing box and press A to open its menu. Aim at a button and press the right Trigger.
- Resize opens the handles. Confirm with A or cancel with B.
- Delete immediately removes only the selected box.
- Press B or select empty space to close the menu. Selecting the same box again also closes it.

Confirmation immediately displays passthrough inside the selected volume. The entire box is visible, including background inside its outline. Volumes are local to the current session.

VolumePassthrough connects to the existing menu, room calibration and right pointer. VolumeCutoutTool manages interaction. VolumePreview draws the handles with VolumeGuide and creates confirmed volumes with the existing UnderlayHole material. The original MainScene and project settings are unchanged by this feature.
