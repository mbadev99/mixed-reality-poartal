using UnityEngine;
using Unity.InferenceEngine;

public class ObjectSegmenter : MonoBehaviour
{
    public enum TargetObject
    {
        Bottle = 39,
        Laptop = 63
    }

    [SerializeField] private ModelAsset model;
    [SerializeField] private Texture2D testImage;
    [SerializeField] private TargetObject target = TargetObject.Bottle;
    [SerializeField, Range(0.1f, 1f)]
    private float confidenceThreshold = 0.25f;

    [SerializeField] private Texture2D preview;
    [SerializeField] private Texture2D objectMask;

    private Worker worker;
    private string status = "Waiting for image";

    private const int W = 640;
    private const int H = 480;
    private const int N = 6300;

    private void Start()
    {
        if (model != null && testImage != null)
            Segment(testImage);
    }

    public void Segment(Texture2D image)
    {
        if (worker == null)
            worker = new Worker(
                ModelLoader.Load(model),
                BackendType.CPU
            );

        var transform = new TextureTransform()
            .SetDimensions(W, H, 3)
            .SetTensorLayout(TensorLayout.NCHW)
            .SetCoordOrigin(CoordOrigin.TopLeft);

        using var input = TextureConverter.ToTensor(
            image, transform
        );

        worker.Schedule(input);

        using var detections =
            ((Tensor<float>)worker.PeekOutput("output0"))
            .ReadbackAndClone();

        using var prototypes =
            ((Tensor<float>)worker.PeekOutput("output1"))
            .ReadbackAndClone();

        float[] boxes = detections.DownloadToArray();
        float[] masks = prototypes.DownloadToArray();

        int best = -1;
        float confidence = confidenceThreshold;

        for (int i = 0; i < N; i++)
        {
            float score =
                boxes[(4 + (int)target) * N + i];

            if (score > confidence)
            {
                confidence = score;
                best = i;
            }
        }

        if (preview != null)
            Destroy(preview);

        if (objectMask != null)
            Destroy(objectMask);

        preview = new Texture2D(W, H, TextureFormat.RGBA32, false);
        objectMask = new Texture2D(W, H, TextureFormat.RGBA32, false);

        Color32[] maskPixels = new Color32[W * H];

        float cx = best >= 0 ? boxes[best] : 0;
        float cy = best >= 0 ? boxes[N + best] : 0;
        float bw = best >= 0 ? boxes[2 * N + best] : 0;
        float bh = best >= 0 ? boxes[3 * N + best] : 0;

        for (int y = 0; y < H; y++)
        {
            for (int x = 0; x < W; x++)
            {
                Color color = image.GetPixelBilinear(
                    (x + 0.5f) / W,
                    1f - (y + 0.5f) / H
                );

                bool inside = false;

                if (best >= 0 &&
                    Mathf.Abs(x - cx) <= bw / 2 &&
                    Mathf.Abs(y - cy) <= bh / 2)
                {
                    int px = x / 4;
                    int py = y / 4;

                    float value = 0;

                    for (int k = 0; k < 32; k++)
                    {
                        float coefficient =
                            boxes[(84 + k) * N + best];

                        float prototype =
                            masks[k * 120 * 160 + py * 160 + px];

                        value += coefficient * prototype;
                    }

                    inside = value > 0;
                }

                int pixel = (H - 1 - y) * W + x;

                maskPixels[pixel] = inside
                    ? new Color32(255, 255, 255, 255)
                    : new Color32(0, 0, 0, 0);

                preview.SetPixel(
                    x, H - 1 - y,
                    inside
                        ? Color.Lerp(color, Color.green, 0.45f)
                        : color
                );
            }
        }

        preview.Apply();

        objectMask.SetPixels32(maskPixels);
        objectMask.Apply();

        status = best >= 0
            ? $"{target}: {confidence:P1}"
            : "No matching object detected";

        Debug.Log("[Segmentation] " + status);
    }

#if UNITY_EDITOR
    private void OnGUI()
    {
        if (preview == null)
            return;

        float width = Mathf.Min(640, Screen.width - 20);
        float height = width * H / W;

        GUI.Label(new Rect(10, 10, width, 25), status);

        GUI.DrawTexture(
            new Rect(10, 40, width, height),
            preview
        );
    }
#endif

    private void OnDestroy()
    {
        worker?.Dispose();

        if (preview != null)
            Destroy(preview);

        if (objectMask != null)
            Destroy(objectMask);
    }
}