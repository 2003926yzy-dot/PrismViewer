using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

[InitializeOnLoad]
public static class PrismAllCharactersAudit
{
    const string Pending="Prism.AllCharactersAudit.Pending";
    [Serializable] public class CharacterRow
    {public string id,name,body,head,hair;public int bodies,heads,hairs,accessories;}
    [Serializable] public class Inventory {public CharacterRow[] characters;public int modelPrefabs;}
    static PrismAllCharactersAudit()=>EditorApplication.playModeStateChanged+=OnMode;
    internal static string Argument(string key)=>Environment.GetCommandLineArgs().Single(a=>a.StartsWith(key+"=",StringComparison.Ordinal)).Substring(key.Length+1);
    internal static bool HasPrefab(CharacterDatabase.BundleEntry e)=>e.containers!=null&&e.containers.Any(p=>p.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase));
    internal static string Prefab(CharacterDatabase.BundleEntry e)=>e?.containers?.FirstOrDefault(p=>p.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase));
    internal static string[] Ids(CharacterDatabase db)=>db.ByCharacter.Keys.Where(id=>!CharacterDatabase.CharIdToName(id).StartsWith("Char_",StringComparison.Ordinal))
        .OrderBy(int.Parse).ToArray();
    public static void Snapshot()
    {
        var host=new GameObject("__AllCharacterInventory");
        try
        {
            var db=host.AddComponent<CharacterDatabase>();db.LoadIndex();
            var output=Argument("-prismAuditDirectory");Directory.CreateDirectory(output);
            var rows=Ids(db).Select(id=>
            {
                var bodies=db.GetDresses(id).Where(HasPrefab).ToArray();var heads=db.GetHeads(id).Where(HasPrefab).ToArray();
                var hairs=db.GetHairs(id).Where(HasPrefab).ToArray();
                return new CharacterRow{id=id,name=CharacterDatabase.CharIdToName(id),body=Prefab(bodies.FirstOrDefault()),
                    head=Prefab(heads.FirstOrDefault()),hair=Prefab(hairs.FirstOrDefault()),bodies=bodies.Length,heads=heads.Length,
                    hairs=hairs.Length,accessories=db.GetAccessories(id).Count(HasPrefab)};
            }).ToArray();
            var targets=db.AllEntries.Where(e=>e.containers!=null&&e.containers.Any(p=>p.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)&&
                new[]{"m_dress_","m_head_","m_hair_","m_acce_"}.Any(prefix=>Path.GetFileName(p).StartsWith(prefix,StringComparison.OrdinalIgnoreCase))))
                .GroupBy(e=>e.BundleName).Select(g=>g.First()).ToArray();
            var inventory=Path.Combine(output,"inventory.json");var targetFile=Path.Combine(output,"all_model_targets.tsv");
            if(File.Exists(inventory)||File.Exists(targetFile))throw new IOException("Inventory already exists");
            File.WriteAllText(inventory,JsonUtility.ToJson(new Inventory{characters=rows,modelPrefabs=targets.Length},true));
            File.WriteAllLines(targetFile,targets.Select(e=>e.BundleName+"\t"+string.Join(";",e.containers)));
            Debug.Log($"[AllCharacterAudit] INVENTORY characters={rows.Length} modelPrefabs={targets.Length}");
            EditorApplication.Exit(0);
        }
        catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        finally{UnityEngine.Object.DestroyImmediate(host);}
    }
    public static void Run()
    {
        PrismCharacterPartCatalogRegression.Validate();
        PrismHairRigBindingRegression.Validate();
        SessionState.SetBool(Pending,true);EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);EditorApplication.EnterPlaymode();
    }
    static void OnMode(PlayModeStateChange state)
    {
        if(state!=PlayModeStateChange.EnteredPlayMode||!SessionState.GetBool(Pending,false))return;
        SessionState.SetBool(Pending,false);MagicaClothRuntimeActivator.EnableGameActivation=true;
        Application.runInBackground=true;Application.targetFrameRate=20;QualitySettings.vSyncCount=0;
        var camera=new GameObject("OffscreenAllCharacterCamera").AddComponent<Camera>();camera.tag="MainCamera";
        camera.fieldOfView=30;camera.nearClipPlane=.05f;camera.farClipPlane=20;camera.allowHDR=false;
        camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.24f,.24f,.24f);
        var light=new GameObject("OffscreenAllCharacterLight").AddComponent<Light>();light.type=LightType.Directional;
        light.intensity=1;light.transform.rotation=Quaternion.Euler(45,-30,0);
        var host=new GameObject("__AllCharacterAudit");host.AddComponent<BundleManager>();host.AddComponent<CharacterDatabase>();
        host.AddComponent<CharacterLoader>();host.AddComponent<AnimationPlayer>();host.AddComponent<ViewerUI>();
        host.AddComponent<PrismAllCharactersObservation>().Camera=camera;
    }
}

public sealed class PrismAllCharactersObservation:MonoBehaviour
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    [Serializable] public class Result
    {
        public string id,name,error,body,head,hair;public string[] missingMeshes,nullSkinBones,nonfiniteMeshes,foreignHairBones;
        public int renderers,vertices,magicaTeams,fallbackSegments;public float loadSeconds,maxHairAnchorDrift;public long unityReservedBytes;
        public bool selectedBodyLoaded,headPresent,hairPresent;
    }
    [Serializable] public class Report {public Result[] results;public bool physicsEnabled=true,noDesktopControl=true;}
    public Camera Camera;
    ViewerUI ui;RenderTexture target;Texture2D[] sheets;string directory,pendingImage;int sheetIndex,column;
    readonly List<Result> results=new();
    readonly List<string> errors=new();
    bool recordErrors;
    static T Field<T>(object obj,string name)=>(T)obj.GetType().GetField(name,Private).GetValue(obj);
    void OnLog(string message,string trace,LogType type)
    {if(recordErrors&&(type==LogType.Exception||type==LogType.Assert)&&errors.Count<16)errors.Add(message);}
    void OnDestroy()
    {
        Application.logMessageReceived-=OnLog;RenderPipelineManager.endCameraRendering-=Capture;
        if(target!=null){target.Release();Destroy(target);}
        if(sheets!=null)foreach(var sheet in sheets)if(sheet!=null)Destroy(sheet);
    }
    void Capture(ScriptableRenderContext context,Camera camera)
    {
        if(camera!=Camera||pendingImage==null)return;
        var texture=new Texture2D(512,640,TextureFormat.RGBA32,false);var old=RenderTexture.active;
        try
        {
            RenderTexture.active=target;texture.ReadPixels(new Rect(0,0,512,640),0,0);texture.Apply();var pixels=texture.GetPixels32();
            for(int y=0;y<320;++y)for(int x=0;x<512;++x)
            {int a=y*512+x,b=(639-y)*512+x;var p=pixels[a];pixels[a]=pixels[b];pixels[b]=p;}
            texture.SetPixels32(pixels);texture.Apply();File.WriteAllBytes(pendingImage,texture.EncodeToPNG());
            sheets[sheetIndex].SetPixels32(column*512,0,512,640,pixels);
            Debug.Log("[AllCharacterAudit] IMAGE "+pendingImage);pendingImage=null;
        }
        finally{RenderTexture.active=old;DestroyImmediate(texture);}
    }
    IEnumerator Start()
    {
        var routine=Run();
        while(true)
        {
            object current=null;Exception error=null;bool next=false;
            try{next=routine.MoveNext();if(next)current=routine.Current;}catch(Exception ex){error=ex;}
            if(error!=null){Debug.LogException(error);EditorApplication.Exit(1);yield break;}
            if(!next)yield break;yield return current;
        }
    }
    IEnumerator Run()
    {
        directory=PrismAllCharactersAudit.Argument("-prismAuditDirectory");Directory.CreateDirectory(directory);
        var ids=PrismAllCharactersAudit.Argument("-prismAuditIds").Split(',');
        if(ids.Length<1||ids.Length>5)throw new InvalidOperationException("Batch is limited to five characters");
        var batch=string.Join("_",ids);var reportFile=Path.Combine(directory,"batch_"+batch+".json");
        if(File.Exists(reportFile))throw new IOException("Batch report exists");
        ui=GetComponent<ViewerUI>();Application.logMessageReceived+=OnLog;
        target=new RenderTexture(512,640,24,RenderTextureFormat.ARGB32);target.Create();Camera.targetTexture=target;
        sheets=new[]{new Texture2D(512*ids.Length,640,TextureFormat.RGBA32,false),new Texture2D(512*ids.Length,640,TextureFormat.RGBA32,false)};
        RenderPipelineManager.endCameraRendering+=Capture;
        var deadline=Time.realtimeSinceStartupAsDouble+120;
        while(!Field<bool>(ui,"_dbReady")){yield return null;if(Time.realtimeSinceStartupAsDouble>deadline)throw new TimeoutException("UI database");}
        for(int index=0;index<ids.Length;++index)
        {
            var id=ids[index];var row=new Result{id=id,name=CharacterDatabase.CharIdToName(id)};results.Add(row);
            errors.Clear();recordErrors=true;var start=Time.realtimeSinceStartupAsDouble;
            ui.enabled=true;typeof(ViewerUI).GetMethod("QueueCharacterSelection",Private).Invoke(ui,new object[]{id});yield return null;
            deadline=start+100;
            while((bool)typeof(ViewerUI).GetProperty("IsCharacterLoadPending",Private).GetValue(ui)||CharacterLoader.Instance.IsSpringPhysicsRefreshPending||
                CharacterLoader.Instance.CurrentModel?.GetComponent<MagicaActivationRunner>() is {IsRunning:true})
            {yield return null;if(Time.realtimeSinceStartupAsDouble>deadline)throw new TimeoutException("Character "+id);}
            ui.enabled=false;var orbit=Camera.GetComponent<OrbitCamera>();if(orbit!=null)orbit.enabled=false;
            row.loadSeconds=(float)(Time.realtimeSinceStartupAsDouble-start);
            var loader=CharacterLoader.Instance;var model=loader.CurrentModel;
            var bodies=Field<List<CharacterDatabase.BundleEntry>>(ui,"_bodies");var bodyIndex=Field<int>(ui,"_selectedBody");
            row.selectedBodyLoaded=bodyIndex>=0&&bodyIndex<bodies.Count;
            row.body=PrismAllCharactersAudit.Prefab(row.selectedBodyLoaded?bodies[bodyIndex]:bodies.FirstOrDefault());
            row.head=PrismAllCharactersAudit.Prefab(Field<List<CharacterDatabase.BundleEntry>>(ui,"_heads").FirstOrDefault());
            row.hair=PrismAllCharactersAudit.Prefab(Field<List<CharacterDatabase.BundleEntry>>(ui,"_hairs").FirstOrDefault());
            if(model==null)throw new InvalidOperationException("Model missing: "+id);
            row.headPresent=loader.CurrentHead!=null;row.hairPresent=loader.CurrentHair!=null;
            for(int i=0;i<20;++i)yield return null;
            var skins=model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            string Name(Transform t)=>UnityEditor.AnimationUtility.CalculateTransformPath(t,model.transform);
            row.renderers=skins.Length;row.vertices=skins.Sum(s=>s.sharedMesh!=null?s.sharedMesh.vertexCount:0);
            row.missingMeshes=skins.Where(s=>s.sharedMesh==null).Select(s=>Name(s.transform)).ToArray();
            row.nullSkinBones=skins.Where(s=>s.sharedMesh!=null&&s.bones.Any(b=>b==null)).Select(s=>Name(s.transform)).ToArray();
            row.foreignHairBones=loader.CurrentHair==null?new[]{"Hair absent"}:loader.CurrentHair.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .SelectMany(s=>s.bones).Where(t=>t!=null&&(t.name=="HAIR"||t.name.StartsWith("HAIR_",StringComparison.Ordinal))&&!t.IsChildOf(loader.CurrentHair.transform))
                .Select(Name).Distinct().ToArray();
            var invalid=new List<string>();var scratch=new Mesh();
            try
            {
                foreach(var skin in skins.Where(s=>s.sharedMesh!=null&&s.gameObject.activeInHierarchy))
                {skin.BakeMesh(scratch);if(scratch.vertices.Any(v=>!float.IsFinite(v.x)||!float.IsFinite(v.y)||!float.IsFinite(v.z)))invalid.Add(Name(skin.transform));}
            }
            finally{DestroyImmediate(scratch);}
            row.nonfiniteMeshes=invalid.ToArray();row.magicaTeams=model.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true).Count(c=>c.IsValid());
            row.fallbackSegments=model.GetComponent<SimpleSpringBonePhysics>()?.SegmentCount??0;
            var map=Field<Dictionary<string,Transform>>(loader,"_boneMap");map.TryGetValue("Head",out var head);
            var follower=loader.CurrentHair?.GetComponent<PrismHairRigFollower>();
            if(head!=null&&follower!=null&&follower.enabled)
            {
                var anchors=follower.LocalBones.Where(t=>t!=null&&!follower.LocalBones.Contains(t.parent)).ToArray();
                var before=anchors.Select(t=>head.InverseTransformPoint(t.position)).ToArray();var rest=head.localRotation;
                head.localRotation=rest*Quaternion.Euler(0,15,0);
                for(int f=0;f<4;++f){yield return null;for(int j=0;j<anchors.Length;++j)row.maxHairAnchorDrift=Mathf.Max(row.maxHairAnchorDrift,Vector3.Distance(before[j],head.InverseTransformPoint(anchors[j].position)));}
                head.localRotation=rest;follower.ApplyNow();
            }
            RecoveredPrismRendererFeature.InvalidateDrawList();column=index;
            for(int yaw=0;yaw<2;++yaw)
            {
                var pivot=new Vector3(0,.9f,0);Camera.transform.position=pivot+Quaternion.Euler(0,yaw*35,0)*new Vector3(0,.05f,3.7f);Camera.transform.LookAt(pivot);
                for(int f=0;f<3;++f)yield return null;sheetIndex=yaw;
                pendingImage=Path.Combine(directory,"character_"+id+"_yaw"+(yaw*35)+".png");
                if(File.Exists(pendingImage))throw new IOException("Image exists: "+pendingImage);
                while(pendingImage!=null){yield return null;if(Time.realtimeSinceStartupAsDouble>deadline)throw new TimeoutException("Image");}
            }
            recordErrors=false;row.error=string.Join(" | ",errors);row.unityReservedBytes=UnityEngine.Profiling.Profiler.GetTotalReservedMemoryLong();
            Debug.Log($"[AllCharacterAudit] RESULT id={id} selectedBodyLoaded={row.selectedBodyLoaded} headPresent={row.headPresent} missingMeshes={row.missingMeshes.Length} nullSkins={row.nullSkinBones.Length} invalid={row.nonfiniteMeshes.Length} foreignHair={row.foreignHairBones.Length} anchorDrift={row.maxHairAnchorDrift:R} unityReservedMiB={row.unityReservedBytes/1048576} loadSeconds={row.loadSeconds:F2}");
            File.WriteAllText(reportFile,JsonUtility.ToJson(new Report{results=results.ToArray()},true));
            if(row.unityReservedBytes>3L*1024*1024*1024)throw new InvalidOperationException("Audit memory budget exceeded; restart a smaller batch");
        }
        for(int i=0;i<2;++i){sheets[i].Apply();File.WriteAllBytes(Path.Combine(directory,"sheet_"+batch+"_yaw"+(i*35)+".png"),sheets[i].EncodeToPNG());}
        Debug.Log($"[AllCharacterAudit] COMPLETE characters={results.Count} physics=True noDesktopControl=True");EditorApplication.Exit(0);
    }
}
