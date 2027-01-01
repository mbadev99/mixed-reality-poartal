using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using AOT;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.XR.OpenXR.Features;
#endif

namespace PoARtal.Cutouts.Tracking
{
#if UNITY_EDITOR
    [OpenXRFeature(
        UiName = "PoARtal Motion Tracking",
        Desc = "Direct OpenXR bridge for PICO Motion Tracker (Object Tracking) via XR_PICO_motion_tracking.",
        Company = "PoARtal",
        Version = "1.0.0",
        FeatureId = "com.poartal.openxr.motion_tracking",
        BuildTargetGroups = new[] { BuildTargetGroup.Android },
        OpenxrExtensionStrings = "XR_PICO_motion_tracking"
    )]
#endif
    public sealed class PoARtalMotionTrackingFeature : OpenXRFeature
    {
        public const string ExtensionName = "XR_PICO_motion_tracking";

        // OpenXR core constants
        private const int XR_SUCCESS = 0;
        private const int XR_TYPE_REFERENCE_SPACE_CREATE_INFO = 37;
        private const int XR_REFERENCE_SPACE_TYPE_LOCAL = 2;
        private const int XR_REFERENCE_SPACE_TYPE_LOCAL_FLOOR_EXT = 1000426000;

        private const ulong XR_SPACE_LOCATION_ORIENTATION_VALID_BIT = 1UL << 0;
        private const ulong XR_SPACE_LOCATION_POSITION_VALID_BIT = 1UL << 1;
        private const ulong XR_SPACE_LOCATION_ORIENTATION_TRACKED_BIT = 1UL << 2;
        private const ulong XR_SPACE_LOCATION_POSITION_TRACKED_BIT = 1UL << 3;

        // XR_PICO_motion_tracking constants (from PICO Native XR SDK 3.0.0 spec)
        private const int XR_TYPE_MOTION_TRACKER_LOCATION_INFO_PICO = 1010002001;
        private const int XR_TYPE_MOTION_TRACKER_SPACE_LOCATION_PICO = 1010002002;
        private const int XR_TYPE_EVENT_DATA_REQUEST_MOTION_TRACKER_COMPLETE_PICO = 1010002004;
        private const int XR_TYPE_EVENT_DATA_MOTION_TRACKER_CONNECTION_STATE_CHANGED_PICO = 1010002005;

        public const int XR_ERROR_MOTION_TRACKER_TYPE_MISMATCH_PICO = -1010002000;
        public const int XR_ERROR_MOTION_TRACKER_COUNT_EXCEEDED_PICO = -1010002001;
        public const int XR_ERROR_MOTION_TRACKING_MODE_MISMATCH_PICO = -1010002002;
        public const int XR_ERROR_MOTION_TRACKER_ID_INVALID_PICO = -1010002003;

        private const int XR_MOTION_TRACKER_CONNECTION_STATE_DISCONNECTED_PICO = 0;
        private const int XR_MOTION_TRACKER_CONNECTION_STATE_CONNECTED_PICO = 1;
        private const uint MaxSafeTrackerCount = 16;

        [StructLayout(LayoutKind.Sequential)]
        private struct XrQuaternionf
        {
            public float x, y, z, w;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XrVector3f
        {
            public float x, y, z;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XrPosef
        {
            public XrQuaternionf orientation;
            public XrVector3f position;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XrReferenceSpaceCreateInfo
        {
            public int type;
            public IntPtr next;
            public int referenceSpaceType;
            public XrPosef poseInReferenceSpace;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XrMotionTrackerLocationInfoPICO
        {
            public int type;
            public IntPtr next;
            public ulong baseSpace;
            public long time;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct XrMotionTrackerSpaceLocationPICO
        {
            public int type;
            public IntPtr next;
            public ulong locationFlags;
            public XrPosef pose;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrGetInstanceProcAddrDelegate(ulong instance, IntPtr name, out IntPtr function);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrPollEventDelegate(ulong instance, IntPtr eventData);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrWaitFrameDelegate(ulong session, IntPtr frameWaitInfo, IntPtr frameState);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrCreateReferenceSpaceDelegate(
            ulong session, ref XrReferenceSpaceCreateInfo createInfo, out ulong space);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrDestroySpaceDelegate(ulong space);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrRequestMotionTrackerDevicePICODelegate(ulong session, uint deviceCount);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int XrLocateMotionTrackerPICODelegate(
            ulong session,
            long trackerId,
            ref XrMotionTrackerLocationInfoPICO locationInfo,
            ref XrMotionTrackerSpaceLocationPICO location);

        private static readonly XrGetInstanceProcAddrDelegate s_hookedGetInstanceProcAddrDelegate = HookedGetInstanceProcAddr;
        private static readonly XrPollEventDelegate s_hookedPollEventDelegate = HookedPollEvent;
        private static readonly XrWaitFrameDelegate s_hookedWaitFrameDelegate = HookedWaitFrame;

        private static IntPtr s_hookedPollEventPtr;
        private static IntPtr s_hookedWaitFramePtr;

        private static XrGetInstanceProcAddrDelegate s_nextGetInstanceProcAddr;
        private static XrPollEventDelegate s_origPollEvent;
        private static XrWaitFrameDelegate s_origWaitFrame;

        private static XrCreateReferenceSpaceDelegate s_createReferenceSpace;
        private static XrDestroySpaceDelegate s_destroySpace;
        private static XrRequestMotionTrackerDevicePICODelegate s_requestMotionTrackerDevice;
        private static XrLocateMotionTrackerPICODelegate s_locateMotionTracker;

        private static readonly object s_stateLock = new();
        private static readonly List<long> s_connectedTrackerIds = new();
        private static readonly Queue<string> s_pendingLogs = new();
        private static long s_predictedDisplayTime;
        private static bool s_requestCompleted;

        public static ulong InstanceHandle { get; private set; }
        public static ulong SessionHandle { get; private set; }
        public static ulong AppSpaceHandle { get; private set; }
        private static ulong s_fallbackSpaceHandle;

        public static bool ExtensionEnabled { get; private set; }
        public static bool SessionRunning { get; private set; }
        public static bool FunctionsResolved =>
            s_requestMotionTrackerDevice != null && s_locateMotionTracker != null;

        public static bool IsReady =>
            ExtensionEnabled &&
            SessionRunning &&
            InstanceHandle != 0 &&
            SessionHandle != 0 &&
            FunctionsResolved &&
            ActiveBaseSpace != 0;

        public static ulong ActiveBaseSpace =>
            AppSpaceHandle != 0 ? AppSpaceHandle : s_fallbackSpaceHandle;

        public static bool HasCompletedRequest
        {
            get { lock (s_stateLock) return s_requestCompleted; }
        }

        protected override IntPtr HookGetInstanceProcAddr(IntPtr func)
        {
            if (func == IntPtr.Zero)
                return base.HookGetInstanceProcAddr(func);

            s_nextGetInstanceProcAddr = Marshal.GetDelegateForFunctionPointer<XrGetInstanceProcAddrDelegate>(func);
            s_hookedPollEventPtr = Marshal.GetFunctionPointerForDelegate(s_hookedPollEventDelegate);
            s_hookedWaitFramePtr = Marshal.GetFunctionPointerForDelegate(s_hookedWaitFrameDelegate);
            return Marshal.GetFunctionPointerForDelegate(s_hookedGetInstanceProcAddrDelegate);
        }

        [MonoPInvokeCallback(typeof(XrGetInstanceProcAddrDelegate))]
        private static int HookedGetInstanceProcAddr(ulong instance, IntPtr namePtr, out IntPtr function)
        {
            function = IntPtr.Zero;
            if (s_nextGetInstanceProcAddr == null)
                return -1;

            int result = s_nextGetInstanceProcAddr(instance, namePtr, out function);
            if (result != XR_SUCCESS || function == IntPtr.Zero || namePtr == IntPtr.Zero)
                return result;

            string name = Marshal.PtrToStringAnsi(namePtr);
            if (name == "xrPollEvent")
            {
                s_origPollEvent = Marshal.GetDelegateForFunctionPointer<XrPollEventDelegate>(function);
                function = s_hookedPollEventPtr;
            }
            else if (name == "xrWaitFrame")
            {
                s_origWaitFrame = Marshal.GetDelegateForFunctionPointer<XrWaitFrameDelegate>(function);
                function = s_hookedWaitFramePtr;
            }

            return result;
        }

        [MonoPInvokeCallback(typeof(XrWaitFrameDelegate))]
        private static int HookedWaitFrame(ulong session, IntPtr frameWaitInfo, IntPtr frameState)
        {
            var orig = s_origWaitFrame;
            if (orig == null)
                return -1;

            int result = orig(session, frameWaitInfo, frameState);
            if (result == XR_SUCCESS && frameState != IntPtr.Zero)
            {
                // XrFrameState: type(0,4) + pad(4,4) + next(8,8) + predictedDisplayTime(16,8)
                long predictedTime = Marshal.ReadInt64(frameState, 16);
                if (predictedTime > 0)
                    Interlocked.Exchange(ref s_predictedDisplayTime, predictedTime);
            }

            return result;
        }

        [MonoPInvokeCallback(typeof(XrPollEventDelegate))]
        private static int HookedPollEvent(ulong instance, IntPtr eventData)
        {
            var orig = s_origPollEvent;
            if (orig == null)
                return -1;

            int result = orig(instance, eventData);
            if (result == XR_SUCCESS && eventData != IntPtr.Zero)
            {
                int eventType = Marshal.ReadInt32(eventData, 0);
                if (eventType == XR_TYPE_EVENT_DATA_REQUEST_MOTION_TRACKER_COMPLETE_PICO)
                {
                    // type(0,4)+pad(4,4)+next(8,8)+trackerCount(16,4)+pad(20,4)+trackerIds(24,8*N)
                    uint count = (uint)Marshal.ReadInt32(eventData, 16);
                    uint safeCount = count > MaxSafeTrackerCount ? MaxSafeTrackerCount : count;

                    lock (s_stateLock)
                    {
                        s_connectedTrackerIds.Clear();
                        for (uint i = 0; i < safeCount; i++)
                        {
                            long id = Marshal.ReadInt64(eventData, 24 + (int)(i * 8));
                            if (id != 0 && !s_connectedTrackerIds.Contains(id))
                                s_connectedTrackerIds.Add(id);
                        }
                        s_requestCompleted = true;
                        EnqueueLogLocked($"RequestComplete event: rawCount={count}, stored={s_connectedTrackerIds.Count}");
                    }
                }
                else if (eventType == XR_TYPE_EVENT_DATA_MOTION_TRACKER_CONNECTION_STATE_CHANGED_PICO)
                {
                    // type(0,4)+pad(4,4)+next(8,8)+trackerId(16,8)+state(24,4)
                    long id = Marshal.ReadInt64(eventData, 16);
                    int state = Marshal.ReadInt32(eventData, 24);

                    lock (s_stateLock)
                    {
                        if (state == XR_MOTION_TRACKER_CONNECTION_STATE_CONNECTED_PICO)
                        {
                            if (id != 0 && !s_connectedTrackerIds.Contains(id))
                                s_connectedTrackerIds.Add(id);
                        }
                        else if (state == XR_MOTION_TRACKER_CONNECTION_STATE_DISCONNECTED_PICO)
                        {
                            s_connectedTrackerIds.Remove(id);
                        }
                        EnqueueLogLocked($"ConnectionChanged event: id={id}, state={state}, active={s_connectedTrackerIds.Count}");
                    }
                }
            }

            return result;
        }

        private static void EnqueueLogLocked(string message)
        {
            if (s_pendingLogs.Count < 32)
                s_pendingLogs.Enqueue(message);
        }

        public static void FlushLogs()
        {
            lock (s_stateLock)
            {
                while (s_pendingLogs.Count > 0)
                    Debug.Log("[PoARtalMT] " + s_pendingLogs.Dequeue());
            }
        }

        protected override bool OnInstanceCreate(ulong xrInstance)
        {
            InstanceHandle = xrInstance;
            ExtensionEnabled = OpenXRRuntime.IsExtensionEnabled(ExtensionName);

            if (ExtensionEnabled)
            {
                ResolveFunction("xrRequestMotionTrackerDevicePICO", out s_requestMotionTrackerDevice);
                ResolveFunction("xrLocateMotionTrackerPICO", out s_locateMotionTracker);
                ResolveFunction("xrCreateReferenceSpace", out s_createReferenceSpace);
                ResolveFunction("xrDestroySpace", out s_destroySpace);
            }

            Debug.Log($"[PoARtalMT] Instance created. ExtensionEnabled={ExtensionEnabled}, FunctionsResolved={FunctionsResolved}");
            return base.OnInstanceCreate(xrInstance);
        }

        protected override void OnSessionCreate(ulong xrSession)
        {
            base.OnSessionCreate(xrSession);
            SessionHandle = xrSession;
            EnsureFallbackSpace();
        }

        protected override void OnAppSpaceChange(ulong xrSpace)
        {
            base.OnAppSpaceChange(xrSpace);
            AppSpaceHandle = xrSpace;
            Debug.Log($"[PoARtalMT] AppSpace updated: {xrSpace}");
        }

        protected override void OnSessionBegin(ulong xrSession)
        {
            base.OnSessionBegin(xrSession);
            SessionRunning = true;
            EnsureFallbackSpace();
            Debug.Log($"[PoARtalMT] Session begun. IsReady={IsReady}, BaseSpace={ActiveBaseSpace}");
        }

        protected override void OnSessionEnd(ulong xrSession)
        {
            SessionRunning = false;
            base.OnSessionEnd(xrSession);
        }

        protected override void OnSessionDestroy(ulong xrSession)
        {
            DestroyFallbackSpace();
            SessionRunning = false;
            SessionHandle = 0;
            AppSpaceHandle = 0;
            lock (s_stateLock)
            {
                s_connectedTrackerIds.Clear();
                s_requestCompleted = false;
            }
            base.OnSessionDestroy(xrSession);
        }

        protected override void OnInstanceDestroy(ulong xrInstance)
        {
            DestroyFallbackSpace();
            InstanceHandle = 0;
            SessionHandle = 0;
            AppSpaceHandle = 0;
            ExtensionEnabled = false;
            SessionRunning = false;
            s_requestMotionTrackerDevice = null;
            s_locateMotionTracker = null;
            s_createReferenceSpace = null;
            s_destroySpace = null;
            s_origPollEvent = null;
            s_origWaitFrame = null;
            Interlocked.Exchange(ref s_predictedDisplayTime, 0);
            lock (s_stateLock)
            {
                s_connectedTrackerIds.Clear();
                s_pendingLogs.Clear();
                s_requestCompleted = false;
            }
            base.OnInstanceDestroy(xrInstance);
        }

        private bool ResolveFunction<T>(string name, out T del) where T : Delegate
        {
            del = null;
            if (InstanceHandle == 0 || xrGetInstanceProcAddr == IntPtr.Zero)
                return false;

            var getProc = Marshal.GetDelegateForFunctionPointer<XrGetInstanceProcAddrDelegate>(xrGetInstanceProcAddr);
            IntPtr namePtr = Marshal.StringToHGlobalAnsi(name);
            try
            {
                int res = getProc(InstanceHandle, namePtr, out IntPtr fnPtr);
                if (res == XR_SUCCESS && fnPtr != IntPtr.Zero)
                {
                    del = Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
                    return true;
                }
                Debug.LogWarning($"[PoARtalMT] Could not resolve '{name}' (XrResult={res}).");
                return false;
            }
            finally
            {
                Marshal.FreeHGlobal(namePtr);
            }
        }

        private void EnsureFallbackSpace()
        {
            if (AppSpaceHandle != 0 || s_fallbackSpaceHandle != 0 || SessionHandle == 0 || s_createReferenceSpace == null)
                return;

            var createInfo = new XrReferenceSpaceCreateInfo
            {
                type = XR_TYPE_REFERENCE_SPACE_CREATE_INFO,
                next = IntPtr.Zero,
                referenceSpaceType = OpenXRRuntime.IsExtensionEnabled("XR_EXT_local_floor")
                    ? XR_REFERENCE_SPACE_TYPE_LOCAL_FLOOR_EXT
                    : XR_REFERENCE_SPACE_TYPE_LOCAL,
                poseInReferenceSpace = new XrPosef
                {
                    orientation = new XrQuaternionf { x = 0f, y = 0f, z = 0f, w = 1f },
                    position = new XrVector3f { x = 0f, y = 0f, z = 0f }
                }
            };

            int res = s_createReferenceSpace(SessionHandle, ref createInfo, out ulong space);
            if (res == XR_SUCCESS && space != 0)
            {
                s_fallbackSpaceHandle = space;
                Debug.Log($"[PoARtalMT] Created fallback reference space (type={createInfo.referenceSpaceType}).");
            }
            else if (createInfo.referenceSpaceType != XR_REFERENCE_SPACE_TYPE_LOCAL)
            {
                createInfo.referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
                res = s_createReferenceSpace(SessionHandle, ref createInfo, out space);
                if (res == XR_SUCCESS && space != 0)
                    s_fallbackSpaceHandle = space;
            }
        }

        private void DestroyFallbackSpace()
        {
            if (s_fallbackSpaceHandle != 0 && s_destroySpace != null)
            {
                s_destroySpace(s_fallbackSpaceHandle);
                s_fallbackSpaceHandle = 0;
            }
        }

        public static int RequestTrackers(uint expectedCount)
        {
            if (!IsReady)
                return -1;

            int res = s_requestMotionTrackerDevice(SessionHandle, expectedCount);
            Debug.Log($"[PoARtalMT] xrRequestMotionTrackerDevicePICO(count={expectedCount}) -> XrResult={res}");
            return res;
        }

        public static void CopyConnectedTrackerIds(List<long> destination)
        {
            destination.Clear();
            lock (s_stateLock)
            {
                for (int i = 0; i < s_connectedTrackerIds.Count; i++)
                    destination.Add(s_connectedTrackerIds[i]);
            }
        }

        public static int TryLocateTracker(
            long trackerId,
            out Vector3 unityLocalPos,
            out Quaternion unityLocalRot,
            out MotionTrackerConfidenceState confidence,
            out ulong rawFlags)
        {
            unityLocalPos = Vector3.zero;
            unityLocalRot = Quaternion.identity;
            confidence = MotionTrackerConfidenceState.Invalid;
            rawFlags = 0;

            if (!IsReady)
                return -1;

            var info = new XrMotionTrackerLocationInfoPICO
            {
                type = XR_TYPE_MOTION_TRACKER_LOCATION_INFO_PICO,
                next = IntPtr.Zero,
                baseSpace = ActiveBaseSpace,
                time = Interlocked.Read(ref s_predictedDisplayTime)
            };

            var loc = new XrMotionTrackerSpaceLocationPICO
            {
                type = XR_TYPE_MOTION_TRACKER_SPACE_LOCATION_PICO,
                next = IntPtr.Zero
            };

            int res = s_locateMotionTracker(SessionHandle, trackerId, ref info, ref loc);
            if (res != XR_SUCCESS)
                return res;

            rawFlags = loc.locationFlags;
            bool orientValid = (rawFlags & XR_SPACE_LOCATION_ORIENTATION_VALID_BIT) != 0;
            bool posValid = (rawFlags & XR_SPACE_LOCATION_POSITION_VALID_BIT) != 0;
            bool orientTracked = (rawFlags & XR_SPACE_LOCATION_ORIENTATION_TRACKED_BIT) != 0;
            bool posTracked = (rawFlags & XR_SPACE_LOCATION_POSITION_TRACKED_BIT) != 0;

            if (orientValid && posValid)
            {
                // OpenXR right-handed (+X right, +Y up, -Z forward) -> Unity left-handed (+X right, +Y up, +Z forward)
                unityLocalPos = new Vector3(loc.pose.position.x, loc.pose.position.y, -loc.pose.position.z);
                unityLocalRot = new Quaternion(
                    -loc.pose.orientation.x,
                    -loc.pose.orientation.y,
                    loc.pose.orientation.z,
                    loc.pose.orientation.w);

                confidence = (orientTracked && posTracked)
                    ? MotionTrackerConfidenceState.SixDoFAccurate
                    : MotionTrackerConfidenceState.StaticAccurate;
            }
            else if (orientValid)
            {
                confidence = MotionTrackerConfidenceState.ThreeDoFAccurate;
            }
            else
            {
                confidence = MotionTrackerConfidenceState.Invalid;
            }

            return XR_SUCCESS;
        }
    }
}
