using System.Collections.Generic;
using System;
using System.Threading;
using UnityEngine;

public class AIRefinementProvider : MonoBehaviour,
    ICutoutPreviewProvider
{
    [Header("References")]
    [SerializeField]
    private StereoCameraProvider cameraProvider;

    [Header("Capture Information")]
    [SerializeField] private Texture2D leftImage;
    [SerializeField] private Texture2D rightImage;

    [SerializeField] private string status;

    private SelectableCutout currentTarget;
    private Action<string> failureCallback;
    private CancellationToken cancellation;
    private bool processing;

    [Header("V13 semi-automatic selection")]
    [Tooltip("Try the projected cutout center once per image. Every mask still requires Use mask.")]
    [SerializeField] bool automaticFirstPoint=true;

    [Header("Point selection")]
    [SerializeField] bool showDiagnostics=true;
    // Display samples and pointer clicks use the same frozen calibration.
    public bool DisplayOnPlane {get;set;}
    Eye displayEye;
    int[] planePixels;

    public bool PlaneToCrop(Vector2 topLeft,out Vector2 uv)
    {
        var local=new Vector3(topLeft.x-.5f,.5f-topLeft.y,0);
        return displayEye.CropPoint(targetPose.MultiplyPoint3x4(local),out uv);
    }

    Color32[] MapToPlane(Color32[] source,int n)
    {
        if(planePixels==null || planePixels.Length!=n*n)
        {
            planePixels=new int[n*n];
            for(int y=0;y<n;y++)
            for(int x=0;x<n;x++)
            {
                var point=new Vector2((x+.5f)/n,1-(y+.5f)/n);
                int i=y*n+x;
                planePixels[i]=-1;
                if(!PlaneToCrop(point,out var uv)) continue;
                planePixels[i]=(n-1-Mathf.RoundToInt(uv.y*(n-1)))*n+Mathf.RoundToInt(uv.x*(n-1));
            }
        }
        var result=new Color32[n*n];
        for(int i=0;i<result.Length;i++)
            if(planePixels[i]>=0) result[i]=source[planePixels[i]];
        return result;
    }

    public Texture2D Diagnostic {get; private set;}
    public bool Picking {get; private set;}
    public Vector2 Suggestion {get; private set;}
    private SelectableCutout marked;
    private Vector3 localPoint;
    private Vector2 choice;

    public void Mark(SelectableCutout target,Transform laser)
    {
        marked=null;
        if(!target || !laser) return;
        var t=target.transform;
        var ray=new Ray(laser.position,laser.forward);
        Vector3 intersection;
        if(target.VolumeTool)
        {
            var collider=target.GetComponent<BoxCollider>();
            if(!collider || !collider.Raycast(ray,out var hit,20)) return;
            intersection=hit.point;
        }
        else
        {
            var plane=new Plane(t.forward,t.position);
            if(!plane.Raycast(ray,out float distance)) return;
            intersection=ray.GetPoint(distance);
        }
        localPoint=t.InverseTransformPoint(intersection);
        if(Mathf.Abs(localPoint.x)>.51f || Mathf.Abs(localPoint.y)>.51f) return;
        marked=target;
        Debug.Log($"[PoARtalAI] A selection {localPoint}");
    }

    [SerializeField] bool enhanceDimCrops=true;
    static Color32[] CropPixels(Texture2D src,RectInt box,bool enhance)
    {
        int n=box.width;
        var pixels=new Color32[n*n];
        var raw=src.GetPixels32();
        int[] hist=new int[256];
        int rows=Mathf.Min(n,src.height), offset=(n-rows)/2;
        for(int y=0;y<rows;y++)
        {
            int from=(src.height-1-box.y-y)*src.width+box.x;
            int dest=(n-1-offset-y)*n;
            Array.Copy(raw,from,pixels,dest,n);
            for(int x=0;x<n;x++)
            {
                var c=raw[from+x];
                hist[(c.r+2*c.g+c.b)/4]++;
            }
        }
        int high=255, tail=n*rows/50;
        while(high>0 && tail>hist[high]) tail-=hist[high--];
        float gain=enhance && high>16 && high<190 ? Mathf.Min(1.35f,205f/high) : 1f;
        var lut=new byte[256];
        for(int i=0;i<256;i++) lut[i]=(byte)Mathf.Min(255,Mathf.RoundToInt(i*gain));
        for(int i=0;i<pixels.Length;i++)
        {
            var c=pixels[i];
            pixels[i]=new Color32(lut[c.r],lut[c.g],lut[c.b],255);
        }
        return pixels;
    }

    [Header("2D windows and doors")]
    [SerializeField] bool windowCorners=false;
    [SerializeField] bool stereoIntersection=false;
    [Header("Multi angle experiment")]
    [Tooltip("1 uses previous stereo mode. 2-6 use one left image per viewpoint.")]
    [SerializeField, Range(1,6)] int photoCount=4;
    [SerializeField,Range(64,128)] int maxGrid=96;
    [SerializeField] bool stereoCheck=true;
    [Tooltip("For a snug box centered on the object only. This is a registration heuristic.")]
    [SerializeField] bool centerInBox=true;
    [SerializeField] bool smoothPlanarEdges=true;
    readonly List<Eye> views=new List<Eye>();
    readonly List<Vector3> directions=new List<Vector3>();
    [Header("V11.1 capture")]
    [SerializeField,Range(0,25)] int minimumViewDegrees=18;
    [SerializeField] bool showViewAngle=true;
    public bool Guiding {get;private set;}
    public bool Moving {get; private set;}
    public int PhotoSerial {get; private set;}
    bool multi;
    public bool CanUseMask {get;private set;}
    bool useMask;
    public void AcceptMask()
    {
        if(!Picking || !CanUseMask) return;
        useMask=true;
        Picking=false;
    }
    [SerializeField,Range(0,24)] int snapPixels=12;
    public bool CornerMode {get; private set;}
    public int PickCount => points.Count;
    readonly List<Vector2> points=new List<Vector2>();
    Vector3[] quad;
    bool undo;
    public void UndoPoint()
    {
        if(CornerMode && Picking && points.Count>0){ undo=true; Picking=false; }
    }

    // Local minimum eigenvalue of the image gradient tensor, biased toward the pointer.
    Vector2 Snap(Color32[] pixels,int n,Vector2 uv)
    {
        int x0=Mathf.RoundToInt(uv.x*(n-1)), y0=Mathf.RoundToInt(uv.y*(n-1));
        int radius=Mathf.Min(snapPixels,n/20);
        if(radius==0) return uv;
        float Gray(int x,int y)
        {
            Color32 c=pixels[(n-1-y)*n+x];
            return .299f*c.r+.587f*c.g+.114f*c.b;
        }
        float best=1800;
        Vector2 found=uv;
        for(int y=Mathf.Max(3,y0-radius);y<=Mathf.Min(n-4,y0+radius);y++)
        for(int x=Mathf.Max(3,x0-radius);x<=Mathf.Min(n-4,x0+radius);x++)
        {
            int d=(x-x0)*(x-x0)+(y-y0)*(y-y0);
            if(d>radius*radius) continue;
            float xx=0,yy=0,xy=0;
            for(int j=y-2;j<=y+2;j++)
            for(int i=x-2;i<=x+2;i++)
            {
                float dx=Gray(i+1,j)-Gray(i-1,j),dy=Gray(i,j+1)-Gray(i,j-1);
                xx+=dx*dx; yy+=dy*dy; xy+=dx*dy;
            }
            float score=.5f*(xx+yy-Mathf.Sqrt((xx-yy)*(xx-yy)+4*xy*xy))/(1+3f*d/(radius*radius));
            if(score>best){ best=score; found=new Vector2(x,y)/(n-1); }
        }
        return found;
    }

    static Mesh WindowMesh(Vector3[] v)
    {
        if(v==null || v.Length!=4) throw new Exception("Missing corners.");
        var mesh=new Mesh {name="Four corner opening"};
        mesh.vertices=v;
        mesh.uv=Array.ConvertAll(v,p=>new Vector2(p.x+.5f,p.y+.5f));
        mesh.triangles=new[]{0,1,2,0,2,3,2,1,0,3,2,0};
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }

    static bool ValidQuad(Vector3[] v)
    {
        float sum=0;
        for(int i=0;i<4;i++)
        {
            var a=v[i]; var b=v[(i+1)%4]; var c=v[(i+2)%4];
            if(Vector3.Cross(b-a,c-b).z<.002f || (b-a).magnitude<.04f) return false;
            sum+=a.x*b.y-a.y*b.x;
        }
        return sum>.04f;
    }


    public void Choose(Vector2 uv)
    {
        if(!Picking) return;
        choice=uv;
        Picking=false;
    }

    private async System.Threading.Tasks.Task<Vector2> Pick(Vector2 suggested,bool second,CancellationToken token,string hint=null)
    {
        if(!showDiagnostics && !CornerMode) return suggested;
        Suggestion=suggested;
        status=hint ?? (second?"Pick right":"Pick object");
        Picking=true;
        try
        {
            while(Picking)
            {
                await Awaitable.NextFrameAsync();
                token.ThrowIfCancellationRequested();
                if(!this || !isActiveAndEnabled) throw new OperationCanceledException();
            }
            if(retakePhoto){
                retakePhoto=false;
                throw new InvalidOperationException("Retake photo");
            }
            return choice;
        }
        finally { Picking=false; }
    }

    // Only an in-memory thumbnail is displayed. No camera images are written to disk.
    void DrawDiagnostic(Texture2D tile,Vector2[] corners,Vector2 prompt,Rect box,Color32[] mask)
    {
        if(!showDiagnostics && !CornerMode) return;
        int n=tile.width;
        if(!Diagnostic || Diagnostic.width!=n)
        {
            if(Diagnostic) Destroy(Diagnostic);
            Diagnostic=new Texture2D(n,n,TextureFormat.RGBA32,false);
            Diagnostic.wrapMode=TextureWrapMode.Clamp;
            Diagnostic.filterMode=DisplayOnPlane && exactPlane ? FilterMode.Point : FilterMode.Bilinear;
        }
        var colors=tile.GetPixels32();
        for(int y=0;y<n;y++)
        for(int x=0;x<n;x++)
        {
            int k=y*n+x;
            if(mask!=null && mask[(y*1024/n)*1024+x*1024/n].a>127)
                colors[k]=Color.Lerp(colors[k],Color.green,.5f);
            colors[k].a=255;
        }
        void Line(Vector2 a,Vector2 b,Color color)
        {
            for(int k=0;k<=n;k++)
            {
                var p=Vector2.Lerp(a,b,k/(float)n);
                int x=Mathf.RoundToInt(p.x*(n-1)),y=Mathf.RoundToInt((1-p.y)*(n-1));
                int r=n/350;
                for(int j=Mathf.Max(0,y-r);j<=Mathf.Min(n-1,y+r);j++)
                for(int i=Mathf.Max(0,x-r);i<=Mathf.Min(n-1,x+r);i++) colors[j*n+i]=color;
            }
        }
        if(!multi) for(int i=0;i<corners.Length;i++)
            for(int bit=1;bit<corners.Length;bit*=2)
                if((i&bit)==0) Line(corners[i],corners[i|bit],Color.cyan);
        if(box.width>0)
        {
            var a=new Vector2(box.xMax,box.yMin); var b=new Vector2(box.xMin,box.yMax);
            Line(box.min,a,Color.yellow); Line(a,box.max,Color.yellow);
            Line(box.max,b,Color.yellow); Line(b,box.min,Color.yellow);
        }
        if(CornerMode)
        {
            foreach(var q in points)
            {
                Line(q-Vector2.right*.018f,q+Vector2.right*.018f,Color.yellow);
                Line(q-Vector2.up*.018f,q+Vector2.up*.018f,Color.yellow);
            }
            if(points.Count==4)
            {
                Vector2 mid=(points[0]+points[1]+points[2]+points[3])*.25f;
                var sorted=points.ToArray();
                Array.Sort(sorted,(a,b)=>Mathf.Atan2(a.y-mid.y,a.x-mid.x).CompareTo(Mathf.Atan2(b.y-mid.y,b.x-mid.x)));
                for(int i=0;i<4;i++) Line(sorted[i],sorted[(i+1)%4],Color.green);
            }
        }
        else
        {
            Line(prompt-Vector2.right*.018f,prompt+Vector2.right*.018f,Color.red);
            Line(prompt-Vector2.up*.018f,prompt+Vector2.up*.018f,Color.red);
        }
        Diagnostic.SetPixels32(DisplayOnPlane ? MapToPlane(colors,n) : colors); Diagnostic.Apply();
    }

    private void Awake()
    {
        if (cameraProvider == null)
            cameraProvider =
                GetComponent<StereoCameraProvider>();
    }

    private void OnEnable()
    {
        if (cameraProvider == null)
            return;

        cameraProvider.OnCaptureCompleted += CaptureCompleted;
        cameraProvider.OnCaptureFailed += CaptureFailed;
    }

    private void OnDisable()
    {
        if (cameraProvider != null)
        {
            cameraProvider.OnCaptureCompleted -= CaptureCompleted;
            cameraProvider.OnCaptureFailed -= CaptureFailed;
        }

        rollback?.Invoke();
        if (processing)
            Finish("Camera provider disabled.");
    }

    public void BeginPreview(
        SelectableCutout target,
        Action<Action, Action> ready,
        Action<string> failed,
        CancellationToken token)
    {
        if (cameraProvider == null ||
            !cameraProvider.isActiveAndEnabled)
        {
            failed("Camera provider unavailable.");
            return;
        }

        if (processing || cameraProvider.IsBusy)
        {
            failed("Camera is busy.");
            return;
        }

        if (target == null)
        {
            failed("No cutout selected.");
            return;
        }

        if(rollback!=null || !Camera.main || ready==null)
        {
            failed("Close previous preview or check MainCamera tag.");
            return;
        }
        if(Diagnostic) Destroy(Diagnostic);
        Diagnostic=null;
        points.Clear(); quad=null;
        views.Clear(); directions.Clear(); Guiding=Moving=false;
        multi=target.VolumeTool!=null && photoCount>1;
        CanUseMask=false; useMask=false; showDiagnostics=true;
        CornerMode=windowCorners && target.VolumeTool==null;
        head=Camera.main.transform;
        startPosition=head.position;
        startRotation=head.rotation;
        targetPose=target.transform.localToWorldMatrix;
        onReady=ready;
        currentTarget = target;
        failureCallback = failed;
        cancellation = token;
        processing = true;

        status = "Capturing stereo images";

        Debug.Log(
            "[PoARtalAI] AI Refine requested for " +
            target.name
        );

        RunSession(token);
    }

    [Header("Capture and precision")]
    [SerializeField] bool exactPlane=true;
    public string PreviewNote {get;private set;}
    public bool CanPreview => !SimpleDual && Moving && views.Count>0 && (!dual || (views.Count==1 && offerRoundPreview));
    [Tooltip("One-view preview for upright round objects only. Multi-view fitting is unchanged.")]
    [SerializeField] bool offerRoundPreview=true;
    [Header("V14.1 checks")]
    [SerializeField] bool probeEnvironmentDepth=true;
    [SerializeField] bool previewWire=true;
    [SerializeField] bool roundMeshCollider=true;
    void ProbeDepth()
    {
        if(!probeEnvironmentDepth)return;
        const string tag="[PoARtalAI] Environment Depth: ";
        try{
            var providers=new List<UnityEngine.XR.ARSubsystems.XROcclusionSubsystem>();
            SubsystemManager.GetSubsystems(providers);
            if(providers.Count==0){Debug.Log(tag+"no Unity occlusion provider");return;}
            foreach(var provider in providers){
                if(!provider.running){Debug.Log(tag+"provider stopped");continue;}
                if(!provider.TryAcquireEnvironmentDepthCpuImage(out var image)){
                    Debug.Log(tag+"CPU frame unavailable, mode "+provider.currentEnvironmentDepthMode);
                    continue;
                }
                using(image){
                    var plane=image.GetPlane(0);
                    var samples=new List<float>();
                    var data=plane.data;
                    for(int j=-3;j<=3;j++)for(int i=-3;i<=3;i++){
                        int k=(image.height/2+j)*plane.rowStride+(image.width/2+i)*plane.pixelStride;
                        if(k<0||k+1>=data.Length)continue;
                        int bits=data[k]|(data[k+1]<<8);float m;
                        if(image.format==UnityEngine.XR.ARSubsystems.XRCpuImage.Format.DepthUint16)m=bits*.001f;
                        else if(image.format==UnityEngine.XR.ARSubsystems.XRCpuImage.Format.DepthFloat32 && k+3<data.Length)
                            m=BitConverter.Int32BitsToSingle(bits|(data[k+2]<<16)|(data[k+3]<<24));
                        else continue;
                        if(m>.05f&&m<20)samples.Add(m);
                    }
                    samples.Sort();
                    Debug.Log(tag+$"{image.width}x{image.height} {image.format} t={image.timestamp:F3} "+
                        (samples.Count>=5?$"center {samples[samples.Count/2]:F3} m":"no usable center"));
                }
            }
        }catch(Exception e){Debug.LogWarning(tag+e.Message);}
    }
    const int Sides141=48;
    static Mesh Revolve(Round14 shape,Matrix4x4 box,Vector3 side,Vector3 axis)
    {
        var inv=box.inverse;
        var pts=new List<Vector3>();var indices=new List<int>();
        int rings=shape.Rings((x,y,z)=>pts.Add(inv.MultiplyVector(side*x+Vector3.up*y+axis*z)),indices,Sides141);
        if(rings<2)throw new Exception("Retake: center object");
        if(box.determinant<0)indices.Reverse();
        var mesh=new Mesh{name="PoARtal round 14.1"};
        mesh.SetVertices(pts);mesh.SetTriangles(indices,0);
        mesh.uv=pts.ConvertAll(v=>new Vector2(v.x+.5f,v.y+.5f)).ToArray();
        mesh.RecalculateNormals();mesh.RecalculateBounds();
        return mesh;
    }
    readonly Dictionary<LineRenderer,int[]> guideIndices=new Dictionary<LineRenderer,int[]>();
    void ShowRings(Transform root,Mesh shape,Transform owner)
    {
        var guide=owner.Find("SelectionOutline");
        var source=guide?guide.GetComponent<LineRenderer>():null;
        if(!source || !source.sharedMaterial){Debug.LogWarning("[PoARtalAI] Missing wire material");return;}
        var v=shape.vertices;
        int n=(v.Length-2)/Sides141;
        void Line(int first,int step,int length,bool loop){
            var go=new GameObject("Round guide");go.layer=root.gameObject.layer;
            go.transform.SetParent(root,false);
            var line=go.AddComponent<LineRenderer>();
            line.useWorldSpace=false;line.loop=loop;line.sharedMaterial=source.sharedMaterial;
            line.startColor=line.endColor=Color.cyan;
            line.widthMultiplier=.0016f/Mathf.Max(.01f,root.lossyScale.magnitude*.57735f);
            line.positionCount=length;
            var map=new int[length];guideIndices[line]=map;
            for(int i=0;i<length;i++){map[i]=first+i*step;line.SetPosition(i,v[map[i]]);}
        }
        for(int i=0;i<9;i++)Line((n-1)*i/8*Sides141,1,Sides141,true);
        for(int j=0;j<Sides141;j+=6)Line(j,Sides141,n,false);
    }
    static void SyncCollider(Transform parent,Mesh mesh)
    {
        const string name="PoARtal round collision 14.1";
        var old=parent.Find(name);
        if(!mesh){
            if(old){old.gameObject.SetActive(false);Destroy(old.gameObject);}
            return;
        }
        var body=parent.GetComponentInParent<Rigidbody>();
        if(body && !body.isKinematic)throw new Exception("Needs static cutout");
        var obj=old?old.gameObject:new GameObject(name);
        obj.layer=parent.gameObject.layer;obj.transform.SetParent(parent,false);
        var col=obj.GetComponent<MeshCollider>();
        if(!col)col=obj.AddComponent<MeshCollider>();
        col.convex=false;col.sharedMesh=mesh;
    }
    [Header("V14.5 guided capture")]
    [Tooltip("Review each mask. Choose Dual, Fast Round or four views on the first photo.")]
    [SerializeField] bool simpleDual=true;
    public bool SimpleDual => multi && simpleDual && enableDual && preferDual;
    enum Method { Dual, Round, Multi }
    Method method;
    public bool ChoosingMethod => SimpleDual && Picking && CanUseMask && views.Count==0;
    public string MethodName => method==Method.Round?"Fast Round":method==Method.Multi?"Multi 4":"Dual 2";
    public string ReviewText => ChoosingMethod ? MethodName+"\nL stick up/down\nTap to change mask" :
        method==Method.Multi ? $"View {views.Count+1}/4\nCheck mask" : "Side mask\nTap to change";
    public void CycleMethod(int direction){
        if(!ChoosingMethod)return;
        method=(Method)(((int)method+3+direction)%3);
        dual=method==Method.Dual;
    }
    int Goal => SimpleDual ? (method==Method.Multi?4:method==Method.Round?1:2) : photoCount;
    public bool WaitingForRetry {get; private set;}
    public bool CanRetakePhoto => SimpleDual && Picking && !CanUseMask;
    bool retakePhoto;
    public void RetryView(){
        if(CanRetakePhoto){ retakePhoto=true; Picking=false; }
        WaitingForRetry=false;
    }
    [SerializeField] bool enableDual=true;
    [SerializeField] bool preferDual=true;
    [SerializeField] bool alignSmallBaseGap=true;
    public bool DualActive=>dual;
    public bool DualChoice=>!SimpleDual && enableDual && Moving && views.Count==1 && !retakeRound;
    bool dual;
    public Action<Vector2> Tune;
    public bool CanRound => offerRoundPreview && CanPreview && views.Count==1;
    bool retakeRound;
    bool previewNow;
    bool CanRetake(){
        if((!offerRoundPreview && !dual) || views.Count!=1 || !multi)return false;
        Vector3 d=views[0].view.inverse.MultiplyPoint3x4(Vector3.zero)-targetPose.MultiplyPoint3x4(Vector3.zero);
        return Mathf.Abs(d.normalized.y)>=.5f;
    }
    public void PreviewNow(){ if(CanPreview){dual=false;previewNow=true;} }
    bool readyFrame;
    string captureError;
    void CaptureCompleted(){ if(processing) readyFrame=true; }
    void CaptureFailed(string message){ if(processing) captureError=message; }
    async System.Threading.Tasks.Task Next(CancellationToken token)
    {
        await Awaitable.NextFrameAsync();
        token.ThrowIfCancellationRequested();
        if(!this || !processing || !head || !currentTarget || !currentTarget.IsSelected)
            throw new Exception("Selection lost");
        if(currentTarget.transform.localToWorldMatrix!=targetPose)
            throw new Exception("Cutout moved");
    }
    async System.Threading.Tasks.Task<bool> Acquire(CancellationToken token,string reason)
    {
        if(Diagnostic) Destroy(Diagnostic);
        Diagnostic=null; CanUseMask=false; useMask=false;
        Moving=views.Count>0; Guiding=multi;
        var center=targetPose.MultiplyPoint3x4(Vector3.zero);
        bool gripReady=false;
        float stable=0, hintUntil=Time.unscaledTime+(reason==null?0:1.6f);
        Vector3 anchor=head.position;
        Quaternion rot=head.rotation;
        while(true)
        {
            await Next(token);
            if(previewNow && CanPreview){Guiding=Moving=false;return false;}
            if(Time.unscaledTime<hintUntil){status=reason;continue;}
            float sep=180;
            foreach(var dir in directions) sep=Mathf.Min(sep,Vector3.Angle(dir,head.position-center));
            string step=SimpleDual ? $"View {views.Count+1}/{Goal} " : multi && !Moving && preferDual && enableDual && !retakeRound ? "Front " : multi ? $"{views.Count+1}/{photoCount} " : "";
            if(Moving && showViewAngle && !SimpleDual) step+=$"{Mathf.FloorToInt(sep)}° ";
            bool canChoose=!SimpleDual && multi && Moving && views.Count==1 && enableDual && !retakeRound;
            if(canChoose){
                var pad=UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
                if(pad.TryGetFeatureValue(UnityEngine.XR.CommonUsages.gripButton,out bool held)){
                    if(!held)gripReady=true;
                    else if(gripReady){
                        gripReady=false;dual=!dual;stable=0;
                        if(dual && CanRetake()){
                            views.Clear();directions.Clear();Moving=false;
                            status="Dual: retake front";hintUntil=Time.unscaledTime+1.3f;continue;
                        }
                    }
                }
            }
            if(dual || (SimpleDual && method==Method.Round)){
                var rel=head.position-center;
                float elevation=Mathf.Asin(Mathf.Clamp(rel.normalized.y,-1,1))*Mathf.Rad2Deg;
                if(Mathf.Abs(elevation)>(SimpleDual?60f:27f)){
                    float extra=Mathf.Abs(rel.y)/Mathf.Tan(55f*Mathf.Deg2Rad)-Vector3.ProjectOnPlane(rel,Vector3.up).magnitude;
                    status=SimpleDual?$"Move farther\n{Mathf.Max(.1f,extra):F1} m":elevation>0?"Lower headset":"Raise headset";stable=0;continue;
                }
                step=SimpleDual?"Front view\n":"Dual front ";
                if(Moving){
                    var front=Vector3.ProjectOnPlane(directions[0],Vector3.up);
                    float az=Vector3.Angle(front,Vector3.ProjectOnPlane(rel,Vector3.up));
                    step=SimpleDual?"Side view\n":$"Dual {az:F0}° ";
                    if(SimpleDual && Vector3.Angle(head.forward,center-head.position)>24f){
                        status="Look at object";stable=0;continue;
                    }
                    if(az<45||az>135){
                        status=SimpleDual ? (az<45?"For depth\nWalk to side":"Move back around")
                            : step+(az<45?"Aim 70-90°":"Move back toward front");stable=0;continue;
                    }
                }
            }
            if(!dual && Moving && sep<minimumViewDegrees)
            {
                status=SimpleDual?"New angle\nMove around":step+(showViewAngle?$"\nMove {Mathf.CeilToInt(minimumViewDegrees-sep)}° more":"Step sideways");
                stable=0;continue;
            }
            if(Vector3.Angle(head.forward,center-head.position)>24f)
                {status="Look at cutout";stable=0;continue;}
            if(!SimpleDual && !dual && multi && !Moving && offerRoundPreview){
                var elevation=Mathf.Asin(Mathf.Clamp((head.position-center).normalized.y,-1,1))*Mathf.Rad2Deg;
                if(retakeRound && Mathf.Abs(elevation)>23){
                    status=(elevation>0?"Lower headset":"Raise headset")+$"\n{Mathf.Abs(elevation):F0}° to <23°";
                    stable=0;continue;
                }
                if(Mathf.Abs(elevation)>27)step="Round: side view\n";
            }
            if(cameraProvider.IsBusy)
            {
                if(Time.unscaledTime-hintUntil>12) throw new Exception("Camera busy");
                status="Camera busy";stable=0;continue;
            }
            if(stable==0 || Vector3.Distance(anchor,head.position)>.012f || Quaternion.Angle(rot,head.rotation)>1.3f)
            {
                stable=Time.unscaledTime;anchor=head.position;rot=head.rotation;
            }
            float hold=Moving ? .85f : SimpleDual ? .75f : .38f;
            float remaining=hold-(Time.unscaledTime-stable);
            status=multi ? step+$"Hold {Mathf.Max(0,remaining):F1}s" : "Hold still";
            if(Time.unscaledTime-stable > hold) break;
        }
        Moving=false;if(!multi)PhotoSerial++;
        readyFrame=false;captureError=null;
        startPosition=head.position;startRotation=head.rotation;
        status="Capturing";
        cameraProvider.Capture();
        float until=Time.unscaledTime+10;
        while(!readyFrame && captureError==null)
        {
            await Next(token);
            if(Time.unscaledTime>until) throw new Exception("Camera timeout");
        }
        if(captureError!=null) throw new Exception(captureError);
        if(Vector3.Distance(startPosition,head.position)>.02f || Quaternion.Angle(startRotation,head.rotation)>2f)
            throw new Exception("Motion: hold still");
        if(multi)PhotoSerial++;
        Guiding=false;
        return true;
    }

    // Assumes OpenXR camera-to-head poses and pixel intrinsics at capture resolution.
    struct Eye
    {
        public Matrix4x4 view;
        public float fx, fy, cx, cy;
        public int w,h;
        public Color32[] mask;

        public Eye(float[] a,int i,Matrix4x4 head,Texture2D image)
        {
            seed=default; crop=default; w=image.width; h=image.height; mask=null;
            fx=a[i]; fy=a[i+1]; cx=a[i+2]; cy=a[i+3];
            if (!(fx>1 && fy>1 && cx>0 && cx<w && cy>0 && cy<h))
                throw new Exception("Check camera intrinsics at capture resolution.");
            Vector3 p=new Vector3(a[i+4],a[i+5],a[i+6]);
            Quaternion q=new Quaternion(-a[i+7],-a[i+8],a[i+9],a[i+10]);
            if(Mathf.Abs(Quaternion.Dot(q,q)-1)>0.05f) throw new Exception("Invalid camera rotation.");
            view=(head*Matrix4x4.TRS(p,q.normalized,Vector3.one)).inverse;
        }

        public bool Project(Vector3 world, out Vector2 pixel)
{
    Vector3 p = view.MultiplyPoint3x4(world);

    pixel = default;

    float depth = -p.z;

    if (depth <= 0.05f)
        return false;

    pixel = new Vector2(
        cx + fx * p.x / depth,
        cy + fy * p.y / depth
    );

    return pixel.x >= 0 &&
           pixel.y >= 0 &&
           pixel.x <= w - 1 &&
           pixel.y <= h - 1;
}

        public RectInt crop;

        public bool CropPoint(Vector3 world,out Vector2 result)
        {
            result=default;
            if(crop.width<2 || !Project(world,out var pixel)) return false;
            result=(pixel-new Vector2(crop.x,crop.y))/(crop.width-1);
            return result.x>=0 && result.x<=1 && result.y>=0 && result.y<=1;
        }
        // Shift the sampling origin only. Never translate the selected transform.
        public void Register(Matrix4x4 world,bool cleanFirst=true)
        {
            // Register only the region touched by the prompt. Ignore detached islands.
            if(cleanFirst)
            {
            int sx=Mathf.RoundToInt((seed.x-crop.x)*1023/(crop.width-1));
            int sy=1023-Mathf.RoundToInt((seed.y-crop.y)*1023/(crop.height-1));
            var source=mask;
            var clean=new Color32[source.Length];
            var pending=new Queue<int>();
            void Push(int x,int y)
            {
                if(x<0 || y<0 || x>=1024 || y>=1024) return;
                int index=y*1024+x;
                if(source[index].a<=127 || clean[index].a>127) return;
                clean[index]=source[index]; pending.Enqueue(index);
            }
            Push(sx,sy);
            for(int radius=1;pending.Count==0 && radius<=5;radius++)
                for(int dy=-radius;dy<=radius && pending.Count==0;dy++)
                    for(int dx=-radius;dx<=radius && pending.Count==0;dx++) Push(sx+dx,sy+dy);
            while(pending.Count>0)
            {
                int k=pending.Dequeue(),x=k%1024,y=k/1024;
                Push(x+1,y);Push(x-1,y);Push(x,y+1);Push(x,y-1);
            }
            mask=clean;
            }
            int xmin=1024,ymin=1024,xmax=-1,ymax=-1,count=0;
            for(int j=0;j<mask.Length;j++)
            {
                if(mask[j].a<=127) continue;
                int x=j%1024,y=1023-j/1024;
                xmin=Math.Min(xmin,x); xmax=Math.Max(xmax,x);
                ymin=Math.Min(ymin,y); ymax=Math.Max(ymax,y); count++;
            }
            if(count<100 || xmin<2 || ymin<2 || xmax>1021 || ymax>1021)
                throw new Exception("Incomplete silhouette. Capture the full object.");
            Vector2 mid=new Vector2(crop.x,crop.y)+new Vector2(xmin+xmax,ymin+ymax)*((crop.width-1)/2046f);
            Project(world.MultiplyPoint3x4(Vector3.zero),out var center);
            Vector2 delta=mid-center;
            if(delta.magnitude>crop.width*.35f) throw new Exception("Mask too far from box.");
            cx+=delta.x; cy+=delta.y;
            if(!cleanFirst) Debug.Log($"[PoARtalAI] Mask registration shift {delta} pixels");
        }
        public Vector2 seed;
        public bool Contains(Vector3 point)
        {
            if(!Project(point,out var uv)) return false;
            int x=Mathf.RoundToInt((uv.x-crop.x)*1023/(crop.width-1));
            int y=Mathf.RoundToInt((uv.y-crop.y)*1023/(crop.height-1));
            return x>=0 && x<1024 && y>=0 && y<1024 && mask[(1023-y)*1024+x].a>127;
        }

            // Invert the exact pinhole mapping used by Project, then intersect local z=0.
        public bool ToPlane(Vector2 uv,Matrix4x4 world,out Vector3 local)
        {
            Vector2 px=uv*(crop.width-1)+new Vector2(crop.x,crop.y);
            var cameraToLocal=world.inverse*view.inverse;
            var origin=cameraToLocal.MultiplyPoint3x4(Vector3.zero);
            var direction=cameraToLocal.MultiplyVector(new Vector3((px.x-cx)/fx,(px.y-cy)/fy,-1));
            local=default;
            if(Mathf.Abs(direction.z)<1e-6f) return false;
            float t=-origin.z/direction.z;
            if(!(t>.05f)) return false;
            local=origin+t*direction;
            if(!(Mathf.Abs(local.x)<=.51f && Mathf.Abs(local.y)<=.51f)) return false;
            local=new Vector3(Mathf.Clamp(local.x,-.5f,.5f),Mathf.Clamp(local.y,-.5f,.5f),0);
            return true;
        }

        async System.Threading.Tasks.Task PickFrame(AIRefinementProvider owner,Texture2D tile,
            Vector2[] corners,Matrix4x4 world,CancellationToken token)
        {
            var pts=owner.points;
            var pixels=tile.GetPixels32();
            var local=new List<Vector3>();
            string hint="Corner 1/4";
            while(pts.Count<4)
            {
                owner.DrawDiagnostic(tile,corners,default,default,null);
                owner.undo=false;
                Vector2 selected=await owner.Pick(default,false,token,hint);
                token.ThrowIfCancellationRequested();
                if(owner.undo && pts.Count>0)
                {
                    pts.RemoveAt(pts.Count-1); local.RemoveAt(local.Count-1);
                    hint=$"Corner {pts.Count+1}/4"; continue;
                }
                var snapped=owner.Snap(pixels,tile.width,selected);
                if(!ToPlane(snapped,world,out var v))
                {
                    snapped=selected;
                    if(!ToPlane(snapped,world,out v)){ hint="Inside cyan"; continue; }
                }
                if(pts.Exists(a=>Vector2.Distance(a,snapped)<.025f)){ hint="New corner"; continue; }
                pts.Add(snapped); local.Add(v);
                hint=$"Corner {pts.Count+1}/4";
                if(pts.Count==4)
                {
                    var q=local.ToArray();
                    var mid=(q[0]+q[1]+q[2]+q[3])*.25f;
                    Array.Sort(q,(a,b)=>Mathf.Atan2(a.y-mid.y,a.x-mid.x).CompareTo(Mathf.Atan2(b.y-mid.y,b.x-mid.x)));
                    if(!ValidQuad(q))
                    {
                        pts.RemoveAt(3); local.RemoveAt(3); hint="Retry 4/4"; continue;
                    }
                    owner.quad=q;
                }
            }
            owner.DrawDiagnostic(tile,corners,default,default,null);
            Debug.Log("[PoARtalAI] Four corners ready");
        }


    public async System.Threading.Tasks.Task<Eye> Fit(AIRefinementProvider owner,int required,MobileSAMSegmenter sam,
            Texture2D image,Matrix4x4 world,bool volume,CancellationToken token)
        {
            if(!Project(world.MultiplyPoint3x4(Vector3.zero),out var center))
                throw new Exception("Center outside camera view.");
            Vector2 lo=center,hi=center;
            var corners=new Vector2[volume?8:4];
            for(int i=0;i<(volume?8:4);i++)
            {
                var corner=new Vector3((i&1)-.5f,((i>>1)&1)-.5f,volume?(i>>2)-.5f:0);
                if(!Project(world.MultiplyPoint3x4(corner),out var pixel))
                {
                    if(!owner.multi || pixel==Vector2.zero)
                        throw new Exception("Keep the full cutout in view.");
                    // Only the box guide may be off-screen. Register still checks mask edges.
                    pixel.x=Mathf.Clamp(pixel.x,0,w-1);
                    pixel.y=Mathf.Clamp(pixel.y,0,h-1);
                }
                corners[i]=pixel;
                lo=Vector2.Min(lo,pixel);
                hi=Vector2.Max(hi,pixel);
            }
            int side=Mathf.CeilToInt(Mathf.Max(hi.x-lo.x,hi.y-lo.y)+1);
            int limit=!volume?w:Mathf.Min(w,h);
            if(owner.multi) side=Math.Min(side,limit);
            if(side<20 || side>limit) throw new Exception("Adjust distance to fit the cutout.");
            side=Mathf.Min(Mathf.CeilToInt(side*(owner.CornerMode ? 1.10f : (owner.multi?1.95f:1.48f))),limit);
            Vector2 mid=(lo+hi)*.5f;
            crop=new RectInt(Mathf.Clamp(Mathf.RoundToInt(mid.x-side*.5f),0,w-side),
                side>h ? -((side-h)/2) : Mathf.Clamp(Mathf.RoundToInt(mid.y-side*.5f),0,h-side),side,side);
            if(owner.DisplayOnPlane){ owner.displayEye=this; owner.planePixels=null; }
            var prompt=(center-new Vector2(crop.x,crop.y))/(side-1);
            Debug.Log($"[PoARtalAI] Crop {crop}, prompt {prompt}");
            var tile=new Texture2D(side,side,TextureFormat.RGBA32,false);
            try
            {
                var sourceRect=crop;
                sourceRect.y=Mathf.Max(0,crop.y);
                tile.SetPixels32(CropPixels(image,sourceRect,owner.enhanceDimCrops));
                tile.wrapMode=TextureWrapMode.Clamp;
                tile.Apply(false,false);
                for(int i=0;i<corners.Length;i++)
                    corners[i]=(corners[i]-new Vector2(crop.x,crop.y))/(side-1);
                if(!owner.automaticFirstPoint && owner.marked && owner.marked==owner.currentTarget &&
                    Project(world.MultiplyPoint3x4(owner.localPoint),out var projected))
                {
                    var q=(projected-new Vector2(crop.x,crop.y))/(side-1);
                    if(q.x>=0 && q.y>=0 && q.x<=1 && q.y<=1) prompt=q;
                }
                if(owner.CornerMode)
                {
                    await PickFrame(owner,tile,corners,world,token);
                    return this;
                }
                owner.CanUseMask=false;
                owner.useMask=false;
                sam.Alternative=0;
                var last=new Vector2(-2,-2);
                bool second=required==1;
                string eye=owner.SimpleDual ? "" : owner.dual ? (owner.views.Count==0?"Front ":"Side ") : owner.multi ? $"{owner.views.Count+1}/{owner.photoCount} " : volume && owner.stereoIntersection ? (second?"R ":"L ") : "";
                string retryHint=null;
                // This flag belongs to this single frozen eye image, never to the session.
                bool pendingAuto=owner.automaticFirstPoint && prompt.x>=0 && prompt.x<=1 &&
                                 prompt.y>=0 && prompt.y<=1;
                while(true)
                {
                    bool automatic=pendingAuto;
                    pendingAuto=false;
                    if(!automatic)
                    {
                        owner.DrawDiagnostic(tile,corners,mask==null?new Vector2(-1,-1):prompt,default,mask);
                        Vector2 next=await owner.Pick(prompt,second,token,eye+(retryHint ??
                            (mask==null?(second?"Same object":"Pick object"):"Retry / Use")));
                        retryHint=null;
                        token.ThrowIfCancellationRequested();
                        if(owner.useMask && mask!=null)
                        {
                            owner.CanUseMask=false;
                            owner.useMask=false;
                            if(owner.SimpleDual && owner.method!=Method.Multi){
                                try{
                                    var candidate=this;
                                    if(owner.centerInBox)candidate.Register(world,false);
                                    var pair=owner.views.Count==0 ? new[]{candidate} : new[]{owner.views[0],candidate};
                                    owner.FitProfiles(pair,world,token);
                                }catch(OperationCanceledException){throw;}
                                catch(Exception ex){
                                    Debug.LogWarning("[PoARtalAI] Fit check: "+ex.Message);
                                    mask=null;retryHint="Tap or retake";continue;
                                }
                            }
                            return this;
                        }
                        prompt=next;
                    }
                    owner.CanUseMask=false;
                    sam.Alternative=Vector2.Distance(last,prompt)<.035f?(sam.Alternative+1)%3:0;
                    last=prompt;
                    seed=prompt*(side-1)+new Vector2(crop.x,crop.y);
                    Debug.Log($"[PoARtalAI] V13 {(automatic ? "Auto center" : "Manual point")} {seed}, right eye={second}");
                    owner.status=owner.SimpleDual?"Finding mask":eye+(automatic?"Auto select":"Processing");
                    owner.DrawDiagnostic(tile,corners,prompt,default,null);
                    try
                    {
                        mask=await sam.SegmentCrop(tile,prompt,token,default);
                        token.ThrowIfCancellationRequested();
                        if(mask==null || mask.Length!=1024*1024)
                            throw new Exception("Unexpected mask dimensions");
                        if(automatic)
                        {
                            int x=Mathf.RoundToInt(prompt.x*1023);
                            int y=1023-Mathf.RoundToInt(prompt.y*1023);
                            if(mask[y*1024+x].a<=127)
                                throw new Exception("Mask missed projected point");
                        }
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception ex) when(automatic)
                    {
                        token.ThrowIfCancellationRequested();
                        Debug.LogWarning("[PoARtalAI] V13 manual fallback: "+ex.Message);
                        mask=null;retryHint="Pick object";
                        continue;
                    }
                    token.ThrowIfCancellationRequested();
                    if(owner.multi && (owner.centerInBox || owner.SimpleDual))
                    {
                        // Validate now so a bad pick can be retried on the same photo.
                        var test=this;
                        try {
                            test.Register(world);
                        }
                        catch(OperationCanceledException){throw;}
                        catch(Exception ex)
                        {
                            Debug.LogWarning("[PoARtalAI] "+ex.Message);
                            mask=null; retryHint=owner.SimpleDual?"Tap object":"Retry mask";
                            continue;
                        }
                        mask=test.mask;
                    }
                    owner.CanUseMask=true;
                }
            }
            finally
            {
                if(sam && !owner.CornerMode) sam.SetImage(null);
                if(tile) UnityEngine.Object.Destroy(tile);
            }
        }
    }

    private Action<Action,Action> onReady;
    private Transform head;
    private Vector3 startPosition;
    private Quaternion startRotation;
    private Matrix4x4 targetPose;
    private readonly Dictionary<MeshFilter,Mesh> owned=new Dictionary<MeshFilter,Mesh>();
    private Action rollback;

    public string Stage => status;
    (Round14 profile,Vector3 side,Vector3 axis) FitProfiles(Eye[] snapshot,Matrix4x4 box,CancellationToken token)
    {
        var eye=snapshot[0];
        var center=box.MultiplyPoint3x4(Vector3.zero);
        var delta=eye.view.inverse.MultiplyPoint3x4(Vector3.zero)-center;
        var axis=Vector3.ProjectOnPlane(delta,Vector3.up).normalized;
        var side=Vector3.Cross(Vector3.up,axis);
        float Half(Vector3 v)=>.5f*(Mathf.Abs(Vector3.Dot(v,box.MultiplyVector(Vector3.right)))+
            Mathf.Abs(Vector3.Dot(v,box.MultiplyVector(Vector3.up)))+
            Mathf.Abs(Vector3.Dot(v,box.MultiplyVector(Vector3.forward))));
        float height=Half(Vector3.up),width=Half(side);
        if(Mathf.Abs(delta.normalized.y)>=(SimpleDual ? .90f : .5f) || axis.sqrMagnitude<.9f)
            throw new Exception("Retake at object height");
        var profile=Round14.Fit(height,width,(u,v)=>eye.Contains(center+side*u+Vector3.up*v),token);
        if(profile==null)throw new Exception("Retake: center object");
        if(snapshot.Length>1){
            if(snapshot.Length!=2)throw new Exception("Retake: need two sides");
            var other=snapshot[1];
            var od=other.view.inverse.MultiplyPoint3x4(Vector3.zero)-center;
            if(Mathf.Abs(od.normalized.y)>=(SimpleDual ? .90f : .51f))throw new Exception("Retake at object height");
            var side2=Vector3.Cross(Vector3.up,od).normalized;
            float cosine=Vector3.Dot(side,side2),sine=Vector3.Dot(axis,side2);
            var second=Round14.Fit(height,Half(side2),(u,v)=>other.Contains(center+side2*u+Vector3.up*v),token);
            profile=Round14.Combine(profile,second,cosine,sine,alignSmallBaseGap &&
                Mathf.Abs(Vector3.Dot(box.MultiplyVector(Vector3.up).normalized,Vector3.up))>.995f);
            if(profile==null)throw new Exception("Retake: try 90 degrees");

            Debug.Log($"[PoARtalAI] V14.5 Dual angle {Mathf.Acos(Mathf.Clamp(cosine,-1,1))*Mathf.Rad2Deg:F1}");
        }
        return (profile,side,axis);
    }

    private async void RunSession(CancellationToken token)
    {
        try
        {
            retakePhoto=false;WaitingForRetry=false;method=Method.Dual;dual=SimpleDual;retakeRound=false;previewNow=false; PreviewNote=null;
            var target=currentTarget;
            var sam=GetComponent<MobileSAMSegmenter>();
            if(!CornerMode && (!sam || !sam.isActiveAndEnabled)) throw new Exception("Enable Mobile SAM");
            var filter=target.GetComponent<MeshFilter>();
            if(!filter || !filter.sharedMesh) throw new Exception("Missing mesh");
            Mesh original=filter.sharedMesh;
            bool volume=target.VolumeTool!=null;
            Eye left=default,right=default;
            string reason=null;
            int attempts=0;
            while(true)
            {
                try
                {
                    if(!await Acquire(token,reason)){
                        if(CanRetake()){
                            retakeRound=true; previewNow=false;
                            views.Clear();directions.Clear();attempts=0;
                            reason="Round: retake side";
                            continue;
                        }
                        left=views[0];break;
                    }
                    token.ThrowIfCancellationRequested();
                    leftImage=cameraProvider.LeftImage;rightImage=cameraProvider.RightImage;
                    var a=cameraProvider.Calibration;
                    if(!leftImage || !rightImage || a==null || a.Length<22) throw new Exception("Missing images");
                    foreach(float f in a) if(float.IsNaN(f)||float.IsInfinity(f)) throw new Exception("Calibration error");
                    var pose=Matrix4x4.TRS(Vector3.Lerp(startPosition,head.position,.5f),
                        Quaternion.Slerp(startRotation,head.rotation,.5f),Vector3.one);
                    if(multi && !SimpleDual)ProbeDepth();
                    left=new Eye(a,0,pose,leftImage);
                    right=new Eye(a,11,pose,rightImage);
                    if(CornerMode){points.Clear();quad=null;}
                    left=await left.Fit(this,-1,sam,leftImage,targetPose,volume,token);
                    token.ThrowIfCancellationRequested();
                    if(stereoCheck && !CornerMode && !SimpleDual)
                    {
                        try { await CheckDepth(left,a,token); }
                        catch(OperationCanceledException){throw;}
                        catch(Exception e){Debug.LogWarning("[PoARtalAI] Depth skipped "+e.Message);}
                        token.ThrowIfCancellationRequested();
                    }
                    if(multi)
                    {
                        if(centerInBox) left.Register(targetPose,false);
                        views.Add(left);
                        directions.Add((pose.MultiplyPoint3x4(Vector3.zero)-targetPose.MultiplyPoint3x4(Vector3.zero)).normalized);
                        Debug.Log("[PoARtalAI] Accepted views "+views.Count);
                        if(!SimpleDual && views.Count==1 && !retakeRound && !dual && enableDual && preferDual && !CanRetake()
                            && Mathf.Abs(directions[0].y)<.45f)
                            dual=true;
                        if(dual && views.Count==2)break;
                        if(retakeRound){previewNow=true;break;}
                        if(SimpleDual && method==Method.Round){previewNow=true;break;}
                        if(views.Count<Goal){reason=null;attempts=0;continue;}
                    }
                    else if(volume && stereoIntersection)
                        right=await right.Fit(this,1,sam,rightImage,targetPose,true,token);
                    break;
                }
                catch(OperationCanceledException){throw;}
                catch(Exception e)
                {
                    token.ThrowIfCancellationRequested();
                    Debug.LogWarning("[PoARtalAI] View "+(views.Count+1)+" failed: "+e.Message);
                    if(!processing || !target || !target.IsSelected || !head || !cameraProvider ||
                       target.transform.localToWorldMatrix!=targetPose || !filter || filter.sharedMesh!=original ||
                       e.Message.Contains("permission") || e.Message.Contains("disabled")) throw;
                    if(SimpleDual && e.Message=="Retake photo"){
                        reason=null;attempts=0;continue;
                    }
                    reason=e.Message.Contains("view") || e.Message.Contains("distance") ? "Step back" :
                        e.Message.Contains("Motion") ? "Hold still" : "Retry camera";
                    if(++attempts>=3)
                    {
                        if(SimpleDual){
                            if(Diagnostic) Destroy(Diagnostic);
                            Diagnostic=null;
                            Guiding=true; Moving=views.Count>0;
                            status=Moving?"Side view":"Front view";
                            WaitingForRetry=true;
                            while(WaitingForRetry) await Next(token);
                            attempts=0; reason=null;
                            continue;
                        }
                        if(views.Count==0) throw;
                        Guiding=Moving=true; status=dual?"Retry: left trigger":"Preview or left trigger";
                        if(Diagnostic) Destroy(Diagnostic);
                        Diagnostic=null;
                        bool released=false;
                        while(!previewNow)
                        {
                            await Next(token);
                            var device=UnityEngine.XR.InputDevices.GetDeviceAtXRNode(UnityEngine.XR.XRNode.LeftHand);
                            if(!device.TryGetFeatureValue(UnityEngine.XR.CommonUsages.triggerButton,out bool pressed))continue;
                            if(!pressed)released=true;
                            else if(released)break;
                        }
                        attempts=0;
                    }
                }
            }
            Guiding=Moving=false;
            status="Fitting";
            await Awaitable.NextFrameAsync();
            token.ThrowIfCancellationRequested();
            if(!this || !target || !target.IsSelected || !filter || filter.sharedMesh!=original ||
                targetPose!=target.transform.localToWorldMatrix)
                throw new Exception("Cutout moved. Retry.");
            var renderer=filter.GetComponent<MeshRenderer>();
            if(!renderer || !renderer.enabled) throw new Exception("Missing active renderer.");
            var locked=targetPose;
            bool madeRound=false;
            bool tryRound=multi && previewNow && views.Count==1 && (SimpleDual || offerRoundPreview);
            Vector3 firstSide=default,firstAxis=default;
            Mesh proposal;
            while(true)
            {
                try
                {
                    if(multi)
                    {
                        int n=Mathf.Clamp(48+12*views.Count+(views.Count==6?8:0),64,Mathf.Clamp(maxGrid,64,128));
                        status=SimpleDual?"Fitting shape":"Fitting "+views.Count;
                        var snapshot=views.ToArray();
                        var box=targetPose;
                        PortalHull10 result;
                        if(tryRound || dual){
                            if(dual && snapshot.Length!=2)throw new Exception("Retake: need two sides");
                            var (profile,side,axis)=FitProfiles(snapshot,box,token);
                            firstSide=side;firstAxis=axis;
                            proposal=Revolve(profile,box,side,axis);
                            madeRound=true;
                            Debug.Log($"[PoARtalAI] V14.1 revolved mesh {proposal.vertexCount} vertices");
                            break;
                        }
                        result=await System.Threading.Tasks.Task.Run(() =>
                            PortalHull10.Make(n,snapshot.Length,(j,x,y,z)=>
                                snapshot[j].Contains(box.MultiplyPoint3x4(new Vector3(x,y,z))),token),token);
                        token.ThrowIfCancellationRequested();
                        if(!this || !processing || !target || !target.IsSelected || !filter ||
                           filter.sharedMesh!=original || locked!=target.transform.localToWorldMatrix)
                            throw new Exception("Cutout moved");
                        if(result.excluded>=0)
                        {
                            Debug.LogWarning($"[PoARtalAI] Excluded inconsistent view {result.excluded+1}");
                            views.RemoveAt(result.excluded);
                        }
                        proposal=Surface(result);
                        Debug.Log($"[PoARtalAI] Surface {n} grid, {result.kept} cells, {result.triangles.Count/3} triangles");
                    }
                    else proposal=CornerMode ? WindowMesh(quad) : Build(left,right,volume,targetPose);
                    break;
                }
                catch(InvalidOperationException) when(multi && views.Count>1)
                {
                    views.RemoveAt(views.Count-1);
                    Debug.LogWarning("[PoARtalAI] Insufficient overlap. Previewing "+views.Count+" earlier view(s).");
                }
            }
            if(multi && offerRoundPreview && views.Count==1 && !madeRound){
                Destroy(proposal);
                throw new Exception("Retry: poor overlap");
            }
            if(multi) PreviewNote=SimpleDual?(dual?"Check fit":madeRound?"Round guess":"Multi "+views.Count):dual?"Dual W100 D100":madeRound?"Round guess":views.Count==1?"1 view only":views.Count+" views";
            Debug.Log($"[PoARtalAI] Fixed pivot {filter.transform.position:F3}, preview bounds center {filter.transform.TransformPoint(proposal.bounds.center):F3}");
            Debug.Log($"[PoARtalAI] Local mesh size {proposal.bounds.size:F3} stereo={right.mask!=null}");
            var preview=new GameObject("AI preview",typeof(MeshFilter),typeof(MeshRenderer));
            preview.layer=filter.gameObject.layer;
            preview.transform.SetParent(filter.transform,false);
            preview.GetComponent<MeshFilter>().sharedMesh=proposal;
            var display=preview.GetComponent<MeshRenderer>();
            display.sharedMaterials=renderer.sharedMaterials;
            display.shadowCastingMode=UnityEngine.Rendering.ShadowCastingMode.Off;
            display.receiveShadows=false;
            if(madeRound && previewWire)ShowRings(preview.transform,proposal,filter.transform);
            if(dual){
                var originalPoints=proposal.vertices;
                var adjusted=new Vector3[originalPoints.Length];
                // Preserve each fitted ellipse center, including off-axis sections.
                // Rings() appends two cap centers after the last complete ring.
                int rimCount=originalPoints.Length-2;
                var centers=new Vector3[originalPoints.Length];
                for(int start=0;start<rimCount;start+=Sides141){
                    Vector3 c=Vector3.zero;
                    for(int j=0;j<Sides141;j++)c+=originalPoints[start+j];
                    c/=Sides141;
                    for(int j=0;j<Sides141;j++)centers[start+j]=c;
                }
                centers[rimCount]=originalPoints[rimCount];
                centers[rimCount+1]=originalPoints[rimCount+1];
                var inverse=locked.inverse;
                float w=1,d=1;
                Tune=change=>{
                    w=Mathf.Clamp(w+change.x,.75f,1.25f);d=Mathf.Clamp(d+change.y,.75f,1.25f);
                    for(int i=0;i<adjusted.Length;i++){
                        var v=locked.MultiplyVector(originalPoints[i]-centers[i]);
                        v+=firstSide*((w-1)*Vector3.Dot(v,firstSide))+firstAxis*((d-1)*Vector3.Dot(v,firstAxis));
                        adjusted[i]=centers[i]+inverse.MultiplyVector(v);
                    }
                    proposal.vertices=adjusted;proposal.RecalculateBounds();proposal.RecalculateNormals();
                    foreach(var line in preview.GetComponentsInChildren<LineRenderer>()){
                        if(line.gameObject.name!="Round guide")continue;
                        var map=guideIndices[line];
                        for(int i=0;i<map.Length;i++)line.SetPosition(i,adjusted[map[i]]);
                    }
                    PreviewNote=$"Dual W{w*100:F0} D{d*100:F0}";
                };
            }
            bool done=false;
            void Close()
            {
                Tune=null;guideIndices.Clear();
                if(filter && locked!=filter.transform.localToWorldMatrix)
                    Debug.LogWarning("[PoARtalAI] Transform changed while preview was visible.");
                if(preview){ preview.SetActive(false); Destroy(preview); }
                if(renderer) renderer.enabled=true;
            }
            void Revert()
            {
                if(done) return;
                done=true;
                rollback=null;
                Close();
                if(proposal) Destroy(proposal);
                status="Preview discarded";
            }
            void Commit()
            {
                if(done || !filter || filter.sharedMesh!=original || !target || !target.IsSelected ||
                   locked!=filter.transform.localToWorldMatrix || !preview)
                    throw new Exception("Preview changed.");
                if(volume)SyncCollider(filter.transform,madeRound&&roundMeshCollider?proposal:null);
                filter.sharedMesh=proposal;
                Close();
                if(owned.TryGetValue(filter,out var old) && old) Destroy(old);
                owned[filter]=proposal;
                done=true;
                rollback=null;
                status="Confirmed";
            }
            rollback=Revert;
            renderer.enabled=false;
            var callback=onReady;
            status="Preview ready";
            Debug.Log("[PoARtalAI] Preview ready: "+(CornerMode?"four corners":volume?(multi?"multi-view hull":stereoIntersection?"stereo hull":"single view volume"):"planar mask"));
            callback(Commit,Revert);
            ResetRequest();
        }
        catch(Exception ex)
        {
            rollback?.Invoke();
            Debug.LogWarning("[PoARtalAI] "+ex.Message);
            if(processing) Finish(ex.Message);
        }
    }

    static Mesh Surface(PortalHull10 result)
    {
        int count=result.xyz.Count/3;
        var positions=new Vector3[count];var uv=new Vector2[count];
        for(int i=0;i<count;i++)
        {
            int k=i*3;
            positions[i]=new Vector3(result.xyz[k],result.xyz[k+1],result.xyz[k+2]);
            uv[i]=new Vector2(positions[i].x+.5f,positions[i].y+.5f);
        }
        var mesh=new Mesh{name="PoARtal surface",indexFormat=UnityEngine.Rendering.IndexFormat.UInt32};
        mesh.vertices=positions; mesh.uv=uv;
        mesh.SetTriangles(result.triangles,0);mesh.RecalculateNormals();mesh.RecalculateBounds();
        return mesh;
    }

    async System.Threading.Tasks.Task CheckDepth(Eye eye,float[] a,CancellationToken token)
    {
        if(leftImage.width!=rightImage.width || leftImage.height!=rightImage.height) return;
        status="Stereo check";
        int w=eye.w,h=eye.h;
        var l=leftImage.GetPixels32();var r=rightImage.GetPixels32();
        // Compare only pixels inside the accepted mask, in original capture coordinates.
        var message=await System.Threading.Tasks.Task.Run(() =>
        {
            byte[] Gray(Color32[] raw)
            {
                var data=new byte[w*h];
                for(int y=0;y<h;y++)
                for(int x=0;x<w;x++){
                    var c=raw[(h-1-y)*w+x];
                    data[y*w+x]=(byte)((c.r+2*c.g+c.b)/4);
                }
                return data;
            }
            var left=Gray(l);var right=Gray(r);
            var ds=new List<int>();int tried=0;
            int step=Math.Max(2,eye.crop.width/75);
            for(int j=-4;j<=4;j++)
            for(int i=-4;i<=4;i++)
            {
                token.ThrowIfCancellationRequested();
                int x=(int)Math.Round(eye.seed.x)+i*step,y=(int)Math.Round(eye.seed.y)+j*step;
                int u=(int)Math.Round((x-eye.crop.x)*1023.0/(eye.crop.width-1));
                int v=(int)Math.Round((y-eye.crop.y)*1023.0/(eye.crop.height-1));
                if(u<0||u>1023||v<0||v>1023||eye.mask[(1023-v)*1024+u].a<=127) continue;
                tried++;
                int d=PortalStereoCheck.Disparity(left,right,w,x,y);
                if(d>0)ds.Add(d);
            }
            ds.Sort();int n=ds.Count;
            string summary=$"[PoARtalAI] Stereo matches {n}/{tried}";
            if(n<8 || n*5<tried || ds[n*3/4]-ds[n/4]>4) return summary+" inconclusive";
            return summary+$" estimated optical depth {eye.fx*Math.Abs(a[15]-a[4])/ds[n/2]:F3} m";
        },token);
        token.ThrowIfCancellationRequested();
        Debug.Log(message);
    }

    private void OnDestroy()
    {
        rollback?.Invoke();

        if(Diagnostic) Destroy(Diagnostic);
        foreach(var entry in owned)
            if(entry.Value && (!entry.Key || entry.Key.sharedMesh!=entry.Value)) Destroy(entry.Value);
    }
    // Intersect calibrated silhouette cones inside the original unit box.
    // Keep only the connected region containing the user's prompt.
    Mesh Build(Eye left,Eye right,bool volume,Matrix4x4 world)
    {
        // On a portal reuse the exact frozen preview lookup, including crop padding.
        bool mapped=!volume && DisplayOnPlane && planePixels!=null && Diagnostic;
        int n=volume?65:(mapped?Diagnostic.width:385), depth=volume?n:1;
        var keep=new bool[n,n,depth];
        bool Inside(int x,int y,int z)=>x>=0 && x<n && y>=0 && y<n && z>=0 && z<depth;
        Vector3 Local(float x,float y,float z)=>new Vector3(x/n-.5f,y/n-.5f,volume?z/n-.5f:0);
        if(!volume)
        {
            int area=0;
            for(int y=0;y<n;y++)
            for(int x=0;x<n;x++)
            {
                bool selected;
                if(mapped)
                {
                    int k=planePixels[y*n+x];
                    selected=k>=0 && left.mask[((k/n)*1024/n)*1024+(k%n)*1024/n].a>127;
                }
                else selected=left.Contains(world.MultiplyPoint3x4(Local(x+.5f,y+.5f,0)));
                keep[x,y,0]=selected;
                if(selected) area++;
            }
            if(area==0) throw new Exception("Mask outside portal.");
            if(!exactPlane && smoothPlanarEdges)
            {
                var old=(bool[,,])keep.Clone();
                for(int y=1;y<n-1;y++)
                for(int x=1;x<n-1;x++)
                {
                    int votes=0;
                    for(int j=-1;j<=1;j++) for(int i=-1;i<=1;i++)
                        if(old[x+i,y+j,0]) votes++;
                    if(votes>=6) keep[x,y,0]=true;
                    else if(votes<=2) keep[x,y,0]=false;
                }
            }
            Debug.Log($"[PoARtalAI] Plane pixels {area}/{n*n}, preview lookup={mapped}");
        }
        else
        {
            float nearest=float.PositiveInfinity;
            Vector3Int seed=default;
            var hit=new bool[n,n,depth];
            var queue=new Queue<Vector3Int>();
            for(int z=0;z<depth;z++)
            for(int y=0;y<n;y++)
            for(int x=0;x<n;x++)
            {
                var p=world.MultiplyPoint3x4(Local(x+.5f,y+.5f,z+.5f));
                hit[x,y,z]=left.Contains(p) && (right.mask==null || right.Contains(p));
                if(!hit[x,y,z]) continue;
                left.Project(p,out var lp);
                float cost=(lp-left.seed).sqrMagnitude;
                if(right.mask!=null){ right.Project(p,out var rp); cost+=(rp-right.seed).sqrMagnitude; }
                if(cost<nearest){ nearest=cost; seed=new Vector3Int(x,y,z); }
            }
            void Add(int x,int y,int z)
            {
                if(!Inside(x,y,z) || !hit[x,y,z] || keep[x,y,z]) return;
                keep[x,y,z]=true;
                queue.Enqueue(new Vector3Int(x,y,z));
            }
            Add(seed.x,seed.y,seed.z);

            int count=0;
            while(queue.Count>0)
            {
                var p=queue.Dequeue(); count++;
                int x=p.x,y=p.y,z=p.z;

                Add(x-1,y,z); Add(x+1,y,z); Add(x,y-1,z); Add(x,y+1,z);
                Add(x,y,z-1); Add(x,y,z+1);
            }
            Debug.Log($"[PoARtalAI] Connected cells {count}/{hit.Length}");
            if(multi && count<hit.Length*.003f)
                throw new InvalidOperationException("Unreliable overlap. Original preserved.");
            if(count<32)
                throw new InvalidOperationException("Too little overlap. Select the same object in both photos.");
            if(count>=hit.Length*.99f)
                throw new Exception("Both masks cover the box. Widen it slightly.");
        }
        var vertices=new List<Vector3>();
        var indices=new List<int>();
        var uv=new List<Vector2>();
        void Vertex(Vector3 v)
        {
            vertices.Add(v);
            uv.Add(new Vector2(v.x+.5f,v.y+.5f));
        }
        void Face(Vector3 c,Vector3 u,Vector3 v)
        {
            int k=vertices.Count;
            Vertex(c-u-v); Vertex(c+u-v); Vertex(c+u+v); Vertex(c-u+v);
            indices.Add(k); indices.Add(k+1); indices.Add(k+2);
            indices.Add(k); indices.Add(k+2); indices.Add(k+3);
        }
        bool Empty(int x,int y,int z)=>!Inside(x,y,z) || !keep[x,y,z];
        Vector3 X=Vector3.right*(.5f/n),Y=Vector3.up*(.5f/n),Z=Vector3.forward*(.5f/n);
        for(int z=0;z<depth;z++)
        for(int y=0;y<n;y++)
        for(int x=0;x<n;x++)
        {
            if(!keep[x,y,z]) continue;
            if(!volume)
            {
                int first=x;
                while(x+1<n && keep[x+1,y,z]) x++;
                var mid=Local((first+x+1)*.5f,y+.5f,0);
                var span=X*(x-first+1);
                if(!exactPlane && smoothPlanarEdges)
                {
                    // Join neighbouring runs at their shared half-row boundary.
                    float Edge(int x0,int row,int direction)
                    {
                        if(row<0 || row>=n) return 0;
                        for(int i=-2;i<=2;i++)
                        {
                            int xx=x0+i*direction;
                            if(!Empty(xx,row,0) && Empty(xx+direction,row,0)) return i*direction*.5f;
                        }
                        return 0;
                    }
                    float a=first+Edge(first,y-1,-1), b=x+1+Edge(x,y-1,1);
                    float upper=first+Edge(first,y+1,-1), d=x+1+Edge(x,y+1,1);
                    if(a>=b){a=first;b=x+1;}
                    if(upper>=d){upper=first;d=x+1;}
                    int k=vertices.Count;
                    Vertex(Local(a,y,0)); Vertex(Local(b,y,0)); Vertex(Local(d,y+1,0)); Vertex(Local(upper,y+1,0));
                    indices.AddRange(new[]{k,k+1,k+2,k,k+2,k+3,k+2,k+1,k,k+3,k+2,k});
                }
                else { Face(mid,span,Y); Face(mid,Y,span); }
                continue;
            }
            var c=Local(x+.5f,y+.5f,z+.5f);
            if(Empty(x+1,y,z)) Face(c+X,Y,Z);
            if(Empty(x-1,y,z)) Face(c-X,Z,Y);
            if(Empty(x,y+1,z)) Face(c+Y,Z,X);
            if(Empty(x,y-1,z)) Face(c-Y,X,Z);
            if(Empty(x,y,z+1)) Face(c+Z,X,Y);
            if(Empty(x,y,z-1)) Face(c-Z,Y,X);
        }
        if(vertices.Count==0) throw new Exception("Empty mesh.");
        var mesh=new Mesh { name="PoARtal AI preview",indexFormat=UnityEngine.Rendering.IndexFormat.UInt32 };
        mesh.SetVertices(vertices);
        mesh.SetUVs(0,uv);
        mesh.SetTriangles(indices,0);
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        return mesh;
    }
    private void Finish(string message)
    {
        var callback = failureCallback;
        bool cancelled = cancellation.IsCancellationRequested;

        ResetRequest();

        if (!cancelled)
            callback?.Invoke(message);
    }

    private void ResetRequest()
    {
        views.Clear(); directions.Clear(); Guiding=Moving=false; multi=false; WaitingForRetry=false;
        onReady=null;
        Picking=false;
        processing = false;
        currentTarget = null;
        failureCallback = null;
    }
}


// Sparse horizontal matching for the PICO pairs. Only use with rectified images.
internal static class PortalStereoCheck
{
    static int Match(byte[] a,byte[] b,int w,int x,int y,int sign)
    {
        const int radius=5, size=121;
        if(x<radius || y<radius+2 || x>=w-radius || y>=a.Length/w-radius-2) return 0;
        int max=System.Math.Min(145,sign<0?x-radius:w-1-x-radius);
        double best=-1; int at=0;
        var scores=new double[max+1];
        for(int d=12;d<=max;d++)
        {
            for(int dy=-1;dy<=1;dy++)
            {
                double aa=0,bb=0,ab=0,sa=0,sb=0;
                for(int j=-radius;j<=radius;j++)
                {
                    int i=(y+j)*w+x-radius, k=i+dy*w+sign*d;
                    for(int t=0;t<11;t++)
                    {
                        int u=a[i+t],v=b[k+t];
                        aa+=u*u;bb+=v*v;ab+=u*v;sa+=u;sb+=v;
                    }
                }
                aa-=sa*sa/size;bb-=sb*sb/size;
                if(aa<25*size || bb<25*size) continue;
                double ncc=(ab-sa*sb/size)/System.Math.Sqrt(aa*bb);
                if(ncc>scores[d]) scores[d]=ncc;
                if(ncc>best){best=ncc;at=d;}
            }
        }
        if(best<.84 || at==12 || at==max) return 0;
        for(int i=12;i<=max;i++)
            if(System.Math.Abs(i-at)>2 && scores[i]>best-.06) return 0;
        return at;
    }
    public static int Disparity(byte[] left,byte[] right,int width,int x,int y)
    {
        int d=Match(left,right,width,x,y,-1);
        if(d==0) return 0;
        int reverse=Match(right,left,width,x-d,y,1);
        return System.Math.Abs(reverse-d)<=1?d:0;
    }
}

// Managed arrays only. Sample inside the original box and surround it with empty cells.
internal sealed class PortalHull10
{
    internal readonly List<float> xyz=new List<float>();
    internal readonly List<int> triangles=new List<int>();
    internal int kept,excluded=-1;
    internal static PortalHull10 Make(int n,int views,Func<int,float,float,float,bool> inside,CancellationToken cancel)
    {
        int m=n+2, layer=m*m, size=layer*m;
        var grid=new byte[size];
        int[] misses=new int[views];int consensus=0;
        for(int z=1;z<=n;z++)
        {
            cancel.ThrowIfCancellationRequested();
            float w=(z-.5f)/n-.5f;
            for(int y=1;y<=n;y++)
            for(int x=1;x<=n;x++)
            {
                float u=(x-.5f)/n-.5f,v=(y-.5f)/n-.5f;
                int missed=-1;
                for(int j=0;j<views;j++)
                {
                    if(inside(j,u,v,w)) continue;
                    if(views<4 || missed!=-1){missed=-2;break;}
                    missed=j;
                }
                int index=x+m*y+layer*z;
                if(missed==-1){grid[index]=1;consensus++;}
                else if(missed>=0){grid[index]=(byte)(3+missed);misses[missed]++;}
            }
        }
        // Exclude at most one grossly inconsistent camera, never a different one per voxel.
        int bad=-1;
        if(views>=4)
        {
            int bestMiss=0,second=0,candidate=-1;
            for(int j=0;j<views;j++)
            {
                if(misses[j]>bestMiss){second=bestMiss;bestMiss=misses[j];candidate=j;}
                else second=Math.Max(second,misses[j]);
            }
            if(bestMiss>3*consensus && bestMiss>4*second && bestMiss>size*.003) bad=candidate;
            for(int i=0;i<size;i++) if(grid[i]>1) grid[i]=(byte)(grid[i]==bad+3?1:0);
        }
        // Retain the largest six-connected region, including off-centre objects.
        var queue=new int[size];
        int[] offsets={1,-1,m,-m,layer,-layer};
        int end=0, best=0, start=0;
        for(int i=0;i<size;i++)
        {
            if(grid[i]!=1) continue;
            int first=end;
            queue[end++]=i; grid[i]=2;
            for(int j=first;j<end;j++)
            {
                if((j&8191)==0) cancel.ThrowIfCancellationRequested();
                foreach(int offset in offsets)
                {
                    int next=queue[j]+offset;
                    if(grid[next]!=1)continue;
                    grid[next]=2;queue[end++]=next;
                }
            }
            if(end-first>best){best=end-first;start=first;}
        }
        if(best<n*n*n*.003 || best>n*n*n*.99) throw new InvalidOperationException("Poor overlap");
        Array.Clear(grid,0,size);
        for(int i=start;i<start+best;i++) grid[queue[i]]=1;
        var result=new PortalHull10{kept=best,excluded=bad};
        var ids=queue;
        int[] step={1,m,layer};
        // One surface-net vertex per mixed cell, at the mean of its edge crossings.
        for(int z=0;z<=n;z++)
        {
            cancel.ThrowIfCancellationRequested();
            for(int y=0;y<=n;y++)
            for(int x=0;x<=n;x++)
            {
                int i=x+y*m+z*layer;
                int sum=grid[i]+grid[i+1]+grid[i+m]+grid[i+m+1]+grid[i+layer]+grid[i+layer+1]+grid[i+layer+m]+grid[i+layer+m+1];
                if(sum==0 || sum==8)continue;
                int count=0;float sx=0,sy=0,sz=0;
                for(int corner=0;corner<8;corner++)
                {
                    int a=corner&1,b=(corner>>1)&1,c=corner>>2;
                    int j=i+a+b*m+c*layer;
                    for(int axis=0;axis<3;axis++)
                    {
                        if((corner&(1<<axis))!=0 || grid[j]==grid[j+step[axis]]) continue;
                        count++;sx+=axis==0?.5f:a;sy+=axis==1?.5f:b;sz+=axis==2?.5f:c;
                    }
                }
                ids[i]=result.xyz.Count/3;
                result.xyz.Add((x-.5f+sx/count)/n-.5f);
                result.xyz.Add((y-.5f+sy/count)/n-.5f);
                result.xyz.Add((z-.5f+sz/count)/n-.5f);
                for(int axis=0;axis<3;axis++)
                {
                    if(grid[i]==grid[i+step[axis]])continue;
                    int u=step[(axis+1)%3],v=step[(axis+2)%3];
                    if(grid[i]==0){int swap=u;u=v;v=swap;}
                    var t=result.triangles;
                    t.Add(ids[i]);t.Add(ids[i-u]);t.Add(ids[i-u-v]);
                    t.Add(ids[i]);t.Add(ids[i-u-v]);t.Add(ids[i-v]);
                }
            }
        }
        return result;
    }
}

// Recover a vertical profile from a centered plane. Metric units throughout.
internal sealed class Round14
{
    const int N=192;
    readonly float[] radius=new float[N],offset=new float[N];
    readonly float half;
    Round14(float halfHeight){half=halfHeight;}
    internal static Round14 Fit(float halfHeight,float halfWidth,Func<float,float,bool> mask,CancellationToken token)
    {
        if(halfHeight<.01f || halfWidth<.005f)return null;
        var p=new Round14(halfHeight);
        int good=0;
        for(int i=0;i<N;i++){
            token.ThrowIfCancellationRequested();
            float y=((i+.5f)*2/N-1)*halfHeight;
            int lo=N,hi=-1,hits=0;
            for(int j=0;j<N;j++){
                if(!mask(((j+.5f)*2/N-1)*halfWidth,y))continue;
                lo=Math.Min(lo,j);hi=j;hits++;
            }
            if(hits<3 || hits*5<4*(hi-lo+1))continue;
            float mid=(lo+hi+1-N)*halfWidth/N;
            if(Math.Abs(mid)>.45f*halfWidth)continue;
            p.offset[i]=mid;
            p.radius[i]=(hi-lo+1)*halfWidth/N;
            good++;
        }
        if(good<N/5)return null;
        var raw=(float[])p.radius.Clone();
        for(int i=1;i<N-1;i++){
            float a=raw[i-1],b=raw[i],c=raw[i+1];
            p.radius[i]=Math.Max(Math.Min(a,b),Math.Min(Math.Max(a,b),c));
            if(b==0)p.offset[i]=(p.offset[i-1]+p.offset[i+1])*.5f;
        }
        return p;
    }
    float[] depth,back;
    float baseShift;
    internal static Round14 Combine(Round14 a,Round14 b,float cos,float sin,bool snap)
    {
        if(a==null||b==null||Math.Abs(sin)<.67f)return null;
        var p=new Round14(a.half){depth=new float[N],back=new float[N]};
        int first=N,last=-1,good=0;
        for(int i=0;i<N;i++){
            float r=a.radius[i],w=b.radius[i];
            if(r<=0||w<=0)continue;
            // Width of an ellipse along the second image's horizontal axis.
            float square=(w*w-r*r*cos*cos)/(sin*sin);
            if(square<=0)continue;
            float d=(float)Math.Sqrt(square);
            float z=(b.offset[i]-a.offset[i]*cos)/sin;
            if(d<r*.23f||d>r*4.3f||Math.Abs(z)>a.half)continue;
            p.radius[i]=r;p.depth[i]=d;p.offset[i]=a.offset[i];p.back[i]=z;
            first=Math.Min(i,first);last=i;good++;
        }
        if(good<N/5||good<(last-first+1)*.8f)return null;
        // Bridge only short internal gaps, then apply the same filter to both axes.
        for(int i=first+1;i<last;i++){
            if(p.radius[i]>0)continue;
            int k=i;while(k<=last&&p.radius[k]==0)k++;
            if(k-i>4)return null;
            foreach(var arr in new[]{p.radius,p.depth,p.offset,p.back})
                for(int j=i;j<k;j++)arr[j]=arr[i-1]+(arr[k]-arr[i-1])*(j-i+1)/(k-i+1);
            i=k;
        }
        foreach(var arr in new[]{p.radius,p.depth,p.offset,p.back}){
            var src=(float[])arr.Clone();
            for(int i=first;i<=last;i++){
                float sum=0,weight=0;
                for(int j=Math.Max(first,i-3);j<=Math.Min(last,i+3);j++){
                    float w=4-Math.Abs(j-i);sum+=src[j]*w;weight+=w;
                }
                arr[i]=sum/weight;
            }
        }
        float gap=(first+.5f)*2*p.half/N;
        if(snap&&gap<=Math.Min(.02f,p.half*.16f))p.baseShift=gap;
        return p;
    }
    internal int Rings(Action<float,float,float> vertex,List<int> triangles,int sides)
    {
        int start=0,len=0,run=0,total=0;
        for(int i=0;i<N;i++){
            if(radius[i]<=0){run=0;continue;}
            run++;total++;
            if(run>len){len=run;start=i+1-run;}
        }
        if(len<N/5||len*5<total*4)return 0;
        float Y(int i)=>((i+.5f)*2/N-1)*half-baseShift;
        void Tri(int a,int b,int c){triangles.Add(a);triangles.Add(b);triangles.Add(c);}
        for(int row=0;row<len;row++){
            int i=start+row;
            for(int j=0;j<sides;j++){
                double a=2*Math.PI*j/sides;
                vertex(offset[i]+radius[i]*(float)Math.Cos(a),Y(i),(back?[i]??0)+(depth?[i]??radius[i])*(float)Math.Sin(a));
                int u=row*sides+j,v=row*sides+(j+1)%sides;
                if(row>0){Tri(u-sides,u,v);Tri(u-sides,v,v-sides);}
            }
        }
        int end=start+len-1,b=len*sides,top=b-sides;
        vertex(offset[start],Y(start),back?[start]??0);vertex(offset[end],Y(end),back?[end]??0);
        for(int j=0;j<sides;j++){
            int next=(j+1)%sides;
            Tri(b,j,next);Tri(b+1,top+next,top+j);
        }
        return len;
    }
    internal bool Inside(float x,float y,float z)
    {
        int i=(int)((y/half+1)*.5f*N);
        if(Math.Abs(y)>half||i<0||i>=N)return false;
        x-=offset[i];
        return x*x+z*z<radius[i]*radius[i];
    }
}
