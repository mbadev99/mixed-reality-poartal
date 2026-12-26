using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Unity.InferenceEngine;

public class MobileSAMSegmenter : MonoBehaviour
{
    [Header("Models")]
    [SerializeField] private ModelAsset encoderModel;
    [SerializeField] private ModelAsset decoderModel;

    [Header("Test")]
    [SerializeField] private Texture2D testImage;
    [SerializeField] private BackendType backend =
        BackendType.GPUCompute;

    private Worker encoder;
    private Worker decoder;
    private Tensor<float> embedding;

    private Texture2D source;
    public Texture2D Mask { get; private set; }

    private const int Size = 1024;
    private const int MaskSize = 256;

    private int resizedWidth;
    private int resizedHeight;

    private Vector2 selectedPoint;
    private bool pending;
    private string status = "Click an object in the image";

    private void Start()
    {
        SetImage(testImage);
    }

    public void SetImage(Texture2D image)
    {
        source = image;

        embedding?.Dispose();
        embedding = null;

        if (Mask != null)
            Destroy(Mask);

        Mask = null;
    }

    private async Task EncodeImage(bool live, CancellationToken token)
    {
        if (source == null)
            throw new Exception("No input image assigned");

        if (encoderModel == null || decoderModel == null)
            throw new Exception("Assign both MobileSAM models");

        if (encoder == null)
            encoder = new Worker(
                ModelLoader.Load(encoderModel), backend
            );

        if (decoder == null)
            decoder = new Worker(
                ModelLoader.Load(decoderModel), backend
            );

        float scale = Size /
            (float)Mathf.Max(source.width, source.height);

        resizedWidth = Mathf.Max(
            1, Mathf.RoundToInt(source.width * scale)
        );

        resizedHeight = Mathf.Max(
            1, Mathf.RoundToInt(source.height * scale)
        );

        int plane = Size * Size;
        float[] data = new float[3 * plane];

        for (int y = 0; y < resizedHeight; y++)
        {
            if(live && y%96==0)
            {
                await Awaitable.NextFrameAsync();
                token.ThrowIfCancellationRequested();
                if(!this || !source) throw new OperationCanceledException();
            }
            for (int x = 0; x < resizedWidth; x++)
            {
                Color c = source.GetPixelBilinear(
                    (x + 0.5f) / resizedWidth,
                    1f - (y + 0.5f) / resizedHeight
                );

                int i = y * Size + x;

                data[i] =
                    (c.r * 255f - 123.675f) / 58.395f;

                data[plane + i] =
                    (c.g * 255f - 116.28f) / 57.12f;

                data[2 * plane + i] =
                    (c.b * 255f - 103.53f) / 57.375f;
            }
        }

        using var input = new Tensor<float>(
            new TensorShape(1, 3, Size, Size), data
        );

        encoder.Schedule(input);

        var encoded = (Tensor<float>)encoder.PeekOutput("embedding");
        var copy = live ? await encoded.ReadbackAndCloneAsync() : encoded.ReadbackAndClone();
        if(!this || token.IsCancellationRequested)
        {
            copy.Dispose();
            throw new OperationCanceledException();
        }
        embedding = copy;

        Debug.Log("[MobileSAM] Image encoded");
    }

    public int Alternative {get;set;}
    private bool running;
    public void Segment(Vector2 point)
    {
        if(running) return;
        Run(point,false,CancellationToken.None).GetAwaiter().GetResult();
    }

    public async Task<Color32[]> SegmentCrop(Texture2D image,Vector2 point,CancellationToken token,Rect box)
    {
        if(running) throw new Exception("Previous inference still finishing.");
        running=true;
        try
        {
            if(source!=image) SetImage(image);
            await Run(point,true,token,box);
            token.ThrowIfCancellationRequested();
            return Mask.GetPixels32();
        }
        finally
        {
            running=false;

        }
    }

    private async Task Run(Vector2 point,bool live,CancellationToken token,Rect box=default)
    {
        if(embedding==null) await EncodeImage(live,token);
        token.ThrowIfCancellationRequested();

        float x = Mathf.Clamp01(point.x)
            * (resizedWidth - 1);

        float y = Mathf.Clamp01(point.y)
            * (resizedHeight - 1);

        // Positive point, followed by padding point.
        float[] points =
        {
            x, y, 1f,
            0f, 0f, -1f
        };

        using var prompt = new Tensor<float>(
            new TensorShape(1, 2, 3), points
        );

        decoder.SetInput("embedding", embedding);
        decoder.SetInput("points", prompt);
        decoder.Schedule();

        var decoded=(Tensor<float>)decoder.PeekOutput("masks");
        using var result=live ? await decoded.ReadbackAndCloneAsync() : decoded.ReadbackAndClone();
        token.ThrowIfCancellationRequested();
        if(!this) throw new OperationCanceledException();

        float[] output = result.DownloadToArray();

        int pixels = MaskSize * MaskSize;

        if (output.Length != 4 * pixels + 4)
            throw new Exception("Unexpected decoder output");

        // Match the photo test: rank the three single-click predictions.
        int[] ranks={1,2,3};
        Array.Sort(ranks,(a,b)=>output[4*pixels+b].CompareTo(output[4*pixels+a]));
        int best=ranks[live ? Alternative : 0];
        Debug.Log($"[PoARtalAI] Mask option {Alternative+1}, score {output[4*pixels+best]:F3}");

        Color32[] maskPixels =
            new Color32[resizedWidth * resizedHeight];

        for (int row = 0; row < resizedHeight; row++)
        {
            if(live && row%180==0)
            {
                await Awaitable.NextFrameAsync();
                token.ThrowIfCancellationRequested();
            }
            for (int col = 0; col < resizedWidth; col++)
            {
                // Interpolate logits before thresholding to avoid 4x4 blocks.
                float u=Mathf.Clamp((col+.5f)*.25f-.5f,0,MaskSize-1);
                float v=Mathf.Clamp((row+.5f)*.25f-.5f,0,MaskSize-1);
                int x0=(int)u,y0=(int)v,x1=Math.Min(x0+1,MaskSize-1);
                int a=best*pixels+y0*MaskSize;
                int b=best*pixels+Math.Min(y0+1,MaskSize-1)*MaskSize;
                float logit=Mathf.Lerp(
                    Mathf.Lerp(output[a+x0],output[a+x1],u-x0),
                    Mathf.Lerp(output[b+x0],output[b+x1],u-x0),v-y0);

                int index =
                    (resizedHeight - 1 - row)
                    * resizedWidth + col;

                maskPixels[index] = logit > 0
                    ? new Color32(255, 255, 255, 255)
                    : new Color32(0, 0, 0, 0);
            }
        }

        if (Mask != null)
            Destroy(Mask);

        Mask = new Texture2D(
            resizedWidth,
            resizedHeight,
            TextureFormat.RGBA32,
            false
        );

        Mask.SetPixels32(maskPixels);
        Mask.Apply();

        float estimatedIoU = output[4 * pixels + best];

        status = $"Object segmented | model score {estimatedIoU:F3}";
        Debug.Log("[MobileSAM] " + status);
    }

    private void Update()
    {
        if (!pending)
            return;

        pending = false;

        try
        {
            Segment(selectedPoint);
        }
        catch (Exception e)
        {
            status = e.Message;
            Debug.LogException(e);
        }
    }

#if UNITY_EDITOR
    private void OnGUI()
    {
        if (source == null)
            return;

        float scale = Mathf.Min(
            650f / source.width,
            (Screen.width - 20f) / source.width,
            (Screen.height - 65f) / source.height
        );

        if (scale <= 0)
            return;

        Rect area = new Rect(
            10, 40,
            source.width * scale,
            source.height * scale
        );

        GUI.Label(
            new Rect(10, 10, Screen.width - 20, 25),
            status
        );

        GUI.DrawTexture(area, source);

        if (Mask != null)
        {
            Color previous = GUI.color;
            GUI.color = new Color(0, 1, 0, 0.45f);
            GUI.DrawTexture(area, Mask);
            GUI.color = previous;
        }

        Event e = Event.current;

        if (e.type == EventType.MouseDown &&
            e.button == 0 &&
            area.Contains(e.mousePosition))
        {
            selectedPoint = new Vector2(
                (e.mousePosition.x - area.x) / area.width,
                (e.mousePosition.y - area.y) / area.height
            );

            pending = true;
            status = "Segmenting...";
            e.Use();
        }
    }
#endif

    private void OnDestroy()
    {
        embedding?.Dispose();
        encoder?.Dispose();
        decoder?.Dispose();

        if (Mask != null)
            Destroy(Mask);
    }
}

