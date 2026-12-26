using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;

public static class ConfigureRefinement
{
    [MenuItem("PoARtal/Connect spatial refinement")]
    static void Connect()
    {
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (scene.name != "Morteza_AutoDetection") throw new System.Exception("Open Morteza_AutoDetection first.");
        var root=scene.GetRootGameObjects().Single(x=>x.name=="CutoutEditMenu");
        var system=scene.GetRootGameObjects().Single(x=>x.name=="ObjectRefinementSystem");
        var bar=root.transform.Find("BackgroundBar");
        var all=bar.GetComponentsInChildren<VRMenuButton>(true);
        var names=new[]{"DeleteButton","ResizeButton","AIRefineButton","ConfirmButton","RejectButton"};
        string Key(string s)=>s.Replace("-","").Replace("Conform","Confirm");
        var buttons=names.Select(n=>all.Single(x=>Key(x.name)==n)).ToArray();
        var icons=new[]{"AIRefine","Confirm","Reject"}.Select(n=>AssetDatabase.LoadAssetAtPath<Sprite>(
            "Assets/_Project/Art/UI/Icons/Icon_"+n+".png")).ToArray();
        if (icons.Any(s=>!s)) throw new System.Exception("Wait for icon import.");
        var images=buttons.Skip(2).Select(b=>b.GetComponentsInChildren<Image>(true)
            .Single(i=>i!=b.GetComponent<Image>() && i.name.Contains("Icon"))).ToArray();
        var labels=buttons.Skip(2).Select(b=>b.GetComponentInChildren<TMPro.TMP_Text>(true)).ToArray();
        Undo.IncrementCurrentGroup();
        int group=Undo.GetCurrentGroup();
        Undo.SetCurrentGroupName("Connect spatial refinement");
        void Record(Object o) => Undo.RecordObject(o,"Connect refinement");
        void Save(Object o) => PrefabUtility.RecordPrefabInstancePropertyModifications(o);
        var provider = system.GetComponent<AIRefinementProvider>() ?? Undo.AddComponent<AIRefinementProvider>(system);
        var menu=root.GetComponent<RefinementMenu>() ?? Undo.AddComponent<RefinementMenu>(root);
        var so=new SerializedObject(menu);
        string[] fields={"deleteButton","resizeButton","refineButton","confirmButton","rejectButton"};
        for(int i=0;i<5;i++) so.FindProperty(fields[i]).objectReferenceValue=buttons[i];
        so.FindProperty("previewProvider").objectReferenceValue=provider;
        so.ApplyModifiedProperties();
        for(int i=0;i<3;i++)
        {
            var go=buttons[i+2].gameObject;
            Record(go); go.name=names[i+2]; go.SetActive(i==0); Save(go);
            var image=images[i];
            Record(image); image.sprite=icons[i]; image.preserveAspect=true; Save(image);
            Record(image.gameObject); image.gameObject.SetActive(true); image.name=icons[i].name; Save(image.gameObject);
            if(labels[i]) { Record(labels[i]); labels[i].text=new[]{"AI Refine","Confirm","Reject"}[i]; Save(labels[i]); }
        }
        Undo.CollapseUndoOperations(group);
        Debug.Log("Spatial refinement connected in the Dev scene. Save with Cmd+S.");
    }
}
