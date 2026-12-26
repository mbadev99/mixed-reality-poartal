using System;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.XR.OpenXR.Features;

[OpenXRFeature(
    UiName = "PoARtal Camera Access",
    Desc = "Stereo camera access for AI refinement",
    Company = "PoARtal",
    Version = "1.0.0",
    FeatureId = "com.poartal.cameraaccess",
    BuildTargetGroups = new[] { BuildTargetGroup.Android },
    OpenxrExtensionStrings =
        "XR_PICO_camera_image XR_EXT_future"
)]
#endif

public class PoARtalCameraFeature : OpenXRFeature
{
    public static readonly object CaptureLock = new object();
    public static ulong InstanceHandle { get; private set; }

    public static ulong SessionHandle { get; private set; }

    public static IntPtr ProcAddress { get; private set; }

    public static bool CameraSupported { get; private set; }

    public static bool SessionRunning { get; private set; }

    public static bool IsReady =>
        CameraSupported &&
        SessionRunning &&
        InstanceHandle != 0 &&
        SessionHandle != 0 &&
        ProcAddress != IntPtr.Zero;

    protected override bool OnInstanceCreate(ulong instance)
    {
        InstanceHandle = instance;
        ProcAddress = xrGetInstanceProcAddr;

        bool camera = OpenXRRuntime.IsExtensionEnabled(
            "XR_PICO_camera_image"
        );

        bool future = OpenXRRuntime.IsExtensionEnabled(
            "XR_EXT_future"
        );

        CameraSupported = camera && future;

        Debug.Log($"[PoARtalAI] Camera extension: {camera}");
        Debug.Log($"[PoARtalAI] Future extension: {future}");

        return base.OnInstanceCreate(instance);
    }

    protected override void OnSessionCreate(ulong session)
    {
        base.OnSessionCreate(session);

        SessionHandle = session;

        Debug.Log("[PoARtalAI] OpenXR session created.");
    }

    protected override void OnSessionBegin(ulong session)
    {
        base.OnSessionBegin(session);

        SessionRunning = true;

        Debug.Log($"[PoARtalAI] Camera bridge ready: {IsReady}");
    }

    protected override void OnSessionEnd(ulong session)
{
    lock (CaptureLock)
    {
        SessionRunning = false;
    }

    base.OnSessionEnd(session);
}

    protected override void OnSessionDestroy(ulong session)
{
    lock (CaptureLock)
    {
        SessionRunning = false;
        SessionHandle = 0;
    }

    base.OnSessionDestroy(session);
}

    protected override void OnInstanceDestroy(ulong instance)
{
    lock (CaptureLock)
    {
        InstanceHandle = 0;
        SessionHandle = 0;
        ProcAddress = IntPtr.Zero;
        CameraSupported = false;
        SessionRunning = false;
    }

    base.OnInstanceDestroy(instance);
}
}