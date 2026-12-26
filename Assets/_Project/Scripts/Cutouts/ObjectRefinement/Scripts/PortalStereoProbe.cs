using UnityEngine;
using UnityEngine.XR.OpenXR;
using System.IO;
using System;

[RequireComponent(typeof(StereoCameraProvider))]
[DisallowMultipleComponent]
public sealed class PortalStereoProbe : MonoBehaviour
{
    [Range(1,10)] public int pairsPerRun = 3;
    int saved;
    StereoCameraProvider source;
    [Serializable] class Data {
        public int width,height;
        public float[] calibration;
        public string[] available,enabled;
        public Matrix4x4 headAtCallback,cutoutAtCallback;
        public bool hasHead,hasTarget;
        public string target;
        public string note="Callback poses only. Calibration per eye fx fy cx cy px py pz qx qy qz qw in native convention.";
    }
    void OnEnable(){
        source=GetComponent<StereoCameraProvider>();
        source.OnCaptureCompleted+=SavePair;
    }
    void OnDisable(){ if(source) source.OnCaptureCompleted-=SavePair; }
    void SavePair(){
        if(saved>=pairsPerRun) return;
        try {
            var l=source.LeftImage;
            var r=source.RightImage;
            if(!l || !r || source.Calibration==null || source.Calibration.Length<22)
                throw new InvalidDataException("Missing stereo data");
            var data=new Data {width=l.width,height=l.height,calibration=source.Calibration};
            var head=Camera.main;
            if(head){data.hasHead=true;data.headAtCallback=head.transform.localToWorldMatrix;}
            var manager=UnityEngine.Object.FindFirstObjectByType<CutoutSelectionManager>();
            var target=manager?manager.SelectedCutout:null;
            if(target){data.hasTarget=true;data.target=target.name;data.cutoutAtCallback=target.transform.localToWorldMatrix;}
            try{
                data.available=OpenXRRuntime.GetAvailableExtensions();
                data.enabled=OpenXRRuntime.GetEnabledExtensions();
            }catch(Exception e){Debug.LogWarning("[PortalProbe] "+e.Message);}
            string dir=Path.Combine(Application.persistentDataPath,"PortalProbe",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff"));
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir,"left.png"),l.EncodeToPNG());
            File.WriteAllBytes(Path.Combine(dir,"right.png"),r.EncodeToPNG());
            File.WriteAllText(Path.Combine(dir,"capture.json"),JsonUtility.ToJson(data,true));
            saved++;
            Debug.Log("[PortalProbe] Saved pair "+saved+" in "+dir);
        } catch(Exception e){Debug.LogError("[PortalProbe] "+e);}
    }
}
