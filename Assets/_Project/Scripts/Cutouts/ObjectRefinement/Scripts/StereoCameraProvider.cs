using System;
using System.Runtime.InteropServices;
using UnityEngine;
using System.Threading;
using System.Threading.Tasks;

#if UNITY_ANDROID
using UnityEngine.Android;
#endif

public class StereoCameraProvider : MonoBehaviour
{
    [Header("Captured Images")]
    [SerializeField] private Texture2D leftImage;
    [SerializeField] private Texture2D rightImage;

    [Header("Camera Information")]
    [SerializeField] private int imageWidth;
    [SerializeField] private int imageHeight;

    public Texture2D LeftImage => leftImage;
    public Texture2D RightImage => rightImage;

    public float[] Calibration { get; private set; }

    public bool IsBusy { get; private set; }

    public event Action OnCaptureCompleted;
    public event Action<string> OnCaptureFailed;

    private const int Capacity = 2048 * 2048 * 4;

#if UNITY_ANDROID && !UNITY_EDITOR

    [DllImport("PoARtalCamera",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern int CaptureStereo(
        ulong instance,
        ulong session,
        IntPtr procAddress,
        [Out] byte[] left,
        [Out] byte[] right,
        int capacity,
        [Out] int[] dimensions,
        [Out] float[] calibration
    );

    private PermissionCallbacks permissionCallbacks;

#endif

    public void RequestCameraPermission()
    {
#if UNITY_ANDROID && !UNITY_EDITOR

        if (Permission.HasUserAuthorizedPermission(
            Permission.Camera))
        {
            Debug.Log("[PoARtalAI] Camera permission granted.");
            return;
        }

        permissionCallbacks = new PermissionCallbacks();

        permissionCallbacks.PermissionGranted += permission =>
        {
            Debug.Log("[PoARtalAI] Camera permission granted.");
        };

        permissionCallbacks.PermissionDenied += permission =>
        {
            ReportFailure("Camera permission denied.");
        };

        Permission.RequestUserPermission(
            Permission.Camera,
            permissionCallbacks
        );

#else
        Debug.Log("[PoARtalAI] Camera requires Android headset.");
#endif
    }

    public bool HasCameraPermission()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        return Permission.HasUserAuthorizedPermission(
            Permission.Camera
        );
#else
        return false;
#endif
    }

    public bool CanCapture()
    {
        return !IsBusy &&
               HasCameraPermission() &&
               PoARtalCameraFeature.IsReady;
    }
public async void Capture()
{
#if UNITY_ANDROID && !UNITY_EDITOR

    if (IsBusy)
        return;

    if (!HasCameraPermission())
    {
        RequestCameraPermission();

        ReportFailure(
            "Grant camera permission, then press AI Refine again."
        );

        return;
    }

    if (!PoARtalCameraFeature.IsReady)
    {
        ReportFailure("OpenXR camera extension is not ready.");
        return;
    }

    IsBusy = true;

    CancellationToken token = destroyCancellationToken;

    ulong instance = PoARtalCameraFeature.InstanceHandle;
    ulong session = PoARtalCameraFeature.SessionHandle;
    IntPtr address = PoARtalCameraFeature.ProcAddress;

    try
    {
        byte[] left = new byte[Capacity];
        byte[] right = new byte[Capacity];

        int[] dimensions = new int[2];
        float[] calibration = new float[22];

        Debug.Log("[PoARtalAI] Starting stereo capture.");

        int result = await Task.Run(() =>
        {
            lock (PoARtalCameraFeature.CaptureLock)
            {
                if (token.IsCancellationRequested ||
                    !PoARtalCameraFeature.IsReady ||
                    PoARtalCameraFeature.SessionHandle != session ||
                    PoARtalCameraFeature.InstanceHandle != instance)
                    return -2;

                return CaptureStereo(
                    instance,
                    session,
                    address,
                    left,
                    right,
                    Capacity,
                    dimensions,
                    calibration
                );
            }
        });

        if (token.IsCancellationRequested)
            return;

        if (result != 1)
        {
            ReportFailure(
                $"Stereo capture failed. Result: {result}"
            );
            return;
        }

        if (!PoARtalCameraFeature.IsReady ||
            PoARtalCameraFeature.SessionHandle != session)
        {
            ReportFailure("OpenXR session changed.");
            return;
        }

        imageWidth = dimensions[0];
        imageHeight = dimensions[1];

        if (imageWidth <= 0 ||
            imageHeight <= 0 ||
            (long)imageWidth * imageHeight * 4 > Capacity)
        {
            ReportFailure("Invalid camera dimensions.");
            return;
        }

        if (leftImage != null)
            Destroy(leftImage);

        if (rightImage != null)
            Destroy(rightImage);

        leftImage = CreateTexture(
            left, imageWidth, imageHeight
        );

        rightImage = CreateTexture(
            right, imageWidth, imageHeight
        );

        Calibration = calibration;

        IsBusy = false;

        Debug.Log(
            $"[PoARtalAI] Stereo capture successful: " +
            $"{imageWidth} x {imageHeight}"
        );

        float baseline = Mathf.Abs(
            calibration[15] - calibration[4]
        );

        Debug.Log(
            $"[PoARtalAI] Camera baseline: " +
            $"{baseline * 1000f:F2} mm"
        );

        OnCaptureCompleted?.Invoke();
    }
    catch (Exception e)
    {
        if (!token.IsCancellationRequested)
            ReportFailure(e.ToString());
    }

#else

    Debug.LogWarning(
        "[PoARtalAI] Stereo capture requires the PICO headset."
    );

#endif
}
    private Texture2D CreateTexture(
        byte[] source, int width, int height)
    {
        int rowSize = width * 4;
        byte[] pixels = new byte[rowSize * height];

        // Convert top-down camera rows to Unity texture rows.
        for (int y = 0; y < height; y++)
        {
            Buffer.BlockCopy(
                source,
                y * rowSize,
                pixels,
                (height - 1 - y) * rowSize,
                rowSize
            );
        }

        Texture2D texture = new Texture2D(
            width,
            height,
            TextureFormat.RGBA32,
            false
        );

        texture.LoadRawTextureData(pixels);
        texture.Apply(false, false);

        return texture;
    }

    private void ReportFailure(string message)
    {
        IsBusy = false;

        Debug.LogWarning("[PoARtalAI] " + message);

        OnCaptureFailed?.Invoke(message);
    }

    private void OnDestroy()
    {
        if (leftImage != null)
            Destroy(leftImage);

        if (rightImage != null)
            Destroy(rightImage);
    }
}