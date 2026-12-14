using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

[InitializeOnLoad]
public static class PrismBodyAssemblyRegression
{
    const string Pending="Prism.BodyAssembly.Pending";
    static PrismBodyAssemblyRegression() => EditorApplication.playModeStateChanged+=OnMode;
    public static void Run()
    {
        PrismHairRigBindingRegression.Validate();
        SessionState.SetBool(Pending,true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    static void OnMode(PlayModeStateChange state)
    {
        if(state!=PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Pending,false)) return;
        SessionState.SetBool(Pending,false);
        MagicaClothRuntimeActivator.EnableGameActivation=false;
        Application.runInBackground=true; Application.targetFrameRate=30; QualitySettings.vSyncCount=0;
        var host=new GameObject("__BodyAssemblyRegression");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>(); host.AddComponent<CharacterLoader>();
        host.AddComponent<PrismBodyAssemblyObservation>();
    }
}

public sealed class PrismBodyAssemblyObservation : MonoBehaviour
{
    const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
    Camera camera;
    RenderTexture target;
    string pendingImage;
    void Capture(ScriptableRenderContext context,Camera source)
    {
        if(source!=camera || pendingImage==null) return;
        var texture=new Texture2D(512,640,TextureFormat.RGBA32,false); var old=RenderTexture.active;
        try
        {
            RenderTexture.active=target; texture.ReadPixels(new Rect(0,0,512,640),0,0); texture.Apply();
            var pixels=texture.GetPixels32();
            for(int y=0;y<320;++y) for(int x=0;x<512;++x)
            {int a=y*512+x,b=(639-y)*512+x;var p=pixels[a];pixels[a]=pixels[b];pixels[b]=p;}
            texture.SetPixels32(pixels); texture.Apply(); File.WriteAllBytes(pendingImage,texture.EncodeToPNG());
            Debug.Log("[BodyAssembly] IMAGE "+pendingImage); pendingImage=null;
        }
        finally {RenderTexture.active=old; DestroyImmediate(texture);}
    }
    void OnDestroy()
    {
        RenderPipelineManager.endCameraRendering-=Capture;
        if(target!=null) {target.Release();Destroy(target);}
    }
    static bool Prefab(CharacterDatabase.BundleEntry entry,string name) => entry.containers!=null && entry.containers.Any(p=>
        string.Equals(Path.GetFileName(p),name,StringComparison.OrdinalIgnoreCase));
    static string PathOf(Transform t,Transform root) => t==null?"null":AnimationUtility.CalculateTransformPath(t,root);
    static void Dump(GameObject root,string tag)
    {
        foreach(var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var mesh=renderer.sharedMesh; var bones=renderer.bones;
            var bounds=new Bounds();
            if(mesh!=null)
            {
                var baked=new Mesh();
                try
                {
                    renderer.BakeMesh(baked);
                    var vertices=baked.vertices;
                    for(int i=0;i<vertices.Length;++i)
                    {
                        var world=renderer.transform.TransformPoint(vertices[i]);
                        if(i==0) bounds=new Bounds(world,Vector3.zero); else bounds.Encapsulate(world);
                    }
                }
                finally {DestroyImmediate(baked);}
            }
            Debug.Log($"[BodyAssembly] {tag} renderer={PathOf(renderer.transform,root.transform)} mesh={mesh?.name} vertices={mesh?.vertexCount} enabled={renderer.enabled} active={renderer.gameObject.activeInHierarchy} bones={bones.Length} nullBones={bones.Count(b=>b==null)} root={PathOf(renderer.rootBone,root.transform)} bakedMin={bounds.min:R} bakedMax={bounds.max:R} rendererPos={renderer.transform.position:R} rendererRot={renderer.transform.eulerAngles:R} rendererScale={renderer.transform.lossyScale:R}");
            foreach(var m in renderer.sharedMaterials.Where(m=>m!=null))
                Debug.Log($"[BodyAssembly] {tag} material={m.name} shader={m.shader?.name} main={(m.HasProperty("_MainTex")?m.GetTexture("_MainTex")?.name:"none")} clip={(m.HasProperty("_UseAlphaClip")?m.GetFloat("_UseAlphaClip"):-1)} cull={(m.HasProperty("_CullMode")?m.GetFloat("_CullMode"):-1)}");
        }
        foreach(var t in root.GetComponentsInChildren<Transform>(true).Where(t=>new[]{"Hips","Head","HAIR","hair_boneGp","LeftFoot","RightFoot","LeftArm","RightArm"}.Contains(t.name)))
            Debug.Log($"[BodyAssembly] {tag} bone={PathOf(t,root.transform)} position={t.position:R} rotation={t.rotation:R} localRotation={t.localRotation:R} scale={t.lossyScale:R}");
    }
    IEnumerator Start()
    {
        var routine=Run();
        while(true)
        {
            object current=null; Exception failure=null; bool next=false;
            try {next=routine.MoveNext(); if(next) current=routine.Current;}
            catch(Exception error) {failure=error;}
            if(failure!=null) {Debug.LogException(failure); EditorApplication.Exit(1); yield break;}
            if(!next) yield break;
            yield return current;
        }
    }
    IEnumerator Run()
    {
        var db=CharacterDatabase.Instance; var loader=CharacterLoader.Instance;
        var images=Environment.GetCommandLineArgs().FirstOrDefault(a=>a.StartsWith("-prismBodyAssemblyImages=",StringComparison.Ordinal))?.Substring("-prismBodyAssemblyImages=".Length);
        if(images!=null)
        {
            Directory.CreateDirectory(images);
            camera=new GameObject("OffscreenBodyAssemblyCamera").AddComponent<Camera>(); camera.tag="MainCamera";
            camera.fieldOfView=30; camera.nearClipPlane=.05f; camera.farClipPlane=20;
            camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.24f,.24f,.24f);camera.allowHDR=false;
            target=new RenderTexture(512,640,24,RenderTextureFormat.ARGB32);target.Create();camera.targetTexture=target;
            var light=new GameObject("OffscreenBodyAssemblyLight").AddComponent<Light>(); light.type=LightType.Directional;
            light.transform.rotation=Quaternion.Euler(45,-30,0);light.intensity=1;
            RenderPipelineManager.endCameraRendering+=Capture;
        }
        double deadline=Time.realtimeSinceStartupAsDouble+150;
        while(!db.IsLoaded) {yield return null; if(Time.realtimeSinceStartupAsDouble>deadline) throw new TimeoutException("Database");}
        var targets=Environment.GetCommandLineArgs().FirstOrDefault(a=>a.StartsWith("-prismBodyAssemblyTargets=",StringComparison.Ordinal));
        if(targets!=null)
        {
            var path=targets.Substring("-prismBodyAssemblyTargets=".Length);
            if(File.Exists(path)) throw new IOException("Target snapshot already exists");
            File.WriteAllLines(path,db.AllEntries.Where(e=>e.containers!=null && e.containers.Any(p=>
                Path.GetFileName(p).StartsWith("m_dress_",StringComparison.OrdinalIgnoreCase) && p.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)))
                .Select(e=>e.BundleName+"\t"+string.Join(";",e.containers)));
        }
        foreach(var sample in new[]{("6","m_dress_0475_06cpwl_00.prefab"),("9","m_dress_2218_09ancs_00.prefab")})
        {
            loader.PrepareCharacterReplacement(); loader.SuspendSpringPhysicsRefresh();
            var body=db.AllEntries.Single(e=>Prefab(e,sample.Item2));
            Debug.Log($"[BodyAssembly] CASE character={sample.Item1} prefab={sample.Item2} bundle={body.BundleName} containers={string.Join(",",body.containers)}");
            yield return loader.PrefetchPartAsync(body);
            var prefab=(GameObject)typeof(CharacterLoader).GetMethod("LoadPrefab",Private).Invoke(loader,new object[]{body});
            var original=Instantiate(prefab); original.name="RawBody";
            MagicaClothRuntimeActivator.NeutralizeAutoBuild(original);
            Dump(original,"raw/"+sample.Item2); DestroyImmediate(original);
            loader.LoadBody(body);
            Dump(loader.CurrentModel,"bodyOnly/"+sample.Item2);
            var head=db.GetHeads(sample.Item1).First(e=>e.containers.Any(p=>p.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)));
            var hair=db.GetHairs(sample.Item1).First(e=>e.containers.Any(p=>p.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)));
            yield return loader.PrefetchPartAsync(head); loader.LoadHead(head);
            yield return loader.PrefetchPartAsync(hair);
            var hairPrefab=(GameObject)typeof(CharacterLoader).GetMethod("LoadPrefab",Private).Invoke(loader,new object[]{hair});
            var rawHair=Instantiate(hairPrefab); rawHair.name="RawHair";
            MagicaClothRuntimeActivator.NeutralizeAutoBuild(rawHair);
            Dump(rawHair,"rawHair/"+sample.Item2);
            var bodyBones=loader.CurrentModel.transform.Find("Body").GetComponentsInChildren<Transform>(true).GroupBy(t=>t.name).ToDictionary(g=>g.Key,g=>g.First());
            foreach(var bone in rawHair.GetComponentsInChildren<Transform>(true).Where(t=>t.name.StartsWith("HAIR",StringComparison.OrdinalIgnoreCase)).Take(14))
                if(bodyBones.TryGetValue(bone.name,out var match)) Debug.Log($"[BodyAssembly] hairRestMismatch character={sample.Item1} bone={bone.name} rotationDeg={Quaternion.Angle(bone.rotation,match.rotation):R} raw={bone.position:R} body={match.position:R}");
            DestroyImmediate(rawHair); loader.LoadHair(hair);
            RecoveredPrismRendererFeature.InvalidateDrawList();
            yield return null; yield return null;
            Dump(loader.CurrentModel,"assembled/"+sample.Item2);
            if(loader.CurrentModel.transform.Find("Body").GetComponentsInChildren<SkinnedMeshRenderer>(true).Any(s=>s.sharedMesh==null))
                throw new InvalidOperationException("Body still has a missing mesh: "+sample.Item2);
            var hairRoot=loader.CurrentHair.transform;
            foreach(var skin in loader.CurrentHair.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if(skin.bones.Any(t=>t!=null && (t.name=="HAIR" || t.name.StartsWith("HAIR_",StringComparison.Ordinal)) && !t.IsChildOf(hairRoot)))
                    throw new InvalidOperationException("Hair skin bound to a costume-owned rig");
            if(images!=null) foreach(int yaw in new[]{0,35})
            {
                var pivot=new Vector3(0,.9f,0);
                camera.transform.position=pivot+Quaternion.Euler(0,yaw,0)*new Vector3(0,.05f,3.6f);camera.transform.LookAt(pivot);
                for(int i=0;i<3;++i) yield return null;
                pendingImage=Path.Combine(images,Path.GetFileNameWithoutExtension(sample.Item2)+"_"+yaw+".png");
                while(pendingImage!=null) {yield return null;if(Time.realtimeSinceStartupAsDouble>deadline)throw new TimeoutException("Capture");}
            }
            if(images!=null && sample.Item1=="9" && Environment.GetCommandLineArgs().Contains("-prismHairGeometryControl"))
            {
                foreach(var skin in loader.CurrentHair.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                {
                    var baked=new Mesh();skin.BakeMesh(baked,true);
                    var ghost=new GameObject("HairGeometryControl_"+skin.name);ghost.transform.SetParent(loader.CurrentHair.transform,false);
                    var local=loader.CurrentHair.transform.worldToLocalMatrix*skin.transform.localToWorldMatrix;
                    ghost.transform.SetLocalPositionAndRotation(local.GetColumn(3),local.rotation);ghost.transform.localScale=local.lossyScale;
                    ghost.AddComponent<MeshFilter>().sharedMesh=baked;
                    var material=new Material(Shader.Find("Prism/ViewerUnlit"));material.SetTexture("_MainTex",skin.sharedMaterial.GetTexture("_MainTex"));
                    material.SetColor("_Color",Color.white);ghost.AddComponent<MeshRenderer>().sharedMaterial=material;
                    skin.gameObject.SetActive(false);
                }
                for(int i=0;i<4;++i)yield return null;
                pendingImage=Path.Combine(images,"2218_hair_geometry_control.png");
                while(pendingImage!=null){yield return null;if(Time.realtimeSinceStartupAsDouble>deadline)throw new TimeoutException("Control");}
            }
            if(Environment.GetCommandLineArgs().Contains("-prismBodyAssemblyTransitions"))
            {
                var retainedHair=loader.CurrentHair;
                var originalRoot=retainedHair.GetComponentsInChildren<SkinnedMeshRenderer>(true).First().rootBone;
                var reference=originalRoot.position;
                var other=db.GetDresses(sample.Item1).First(e=>e.BundleName!=body.BundleName && e.containers.Any(p=>p.EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)));
                yield return loader.PrefetchPartAsync(other);
                loader.LoadBody(other);for(int i=0;i<4;++i)yield return null;
                loader.LoadBody(body);for(int i=0;i<4;++i)yield return null;
                if(loader.CurrentHair!=retainedHair || originalRoot==null || !originalRoot.IsChildOf(retainedHair.transform) ||
                    Vector3.Distance(originalRoot.position,reference)>1e-5f)
                    throw new InvalidOperationException("Retained hairstyle was destroyed or drifted across outfit replacement");
                Debug.Log($"[BodyAssembly] TRANSITION PASS character={sample.Item1} ownHairRetained=True maxRootDrift={Vector3.Distance(originalRoot.position,reference):R}");
            }
        }
        Debug.Log("[BodyAssembly] INSPECTION COMPLETE noPhysics=True noDesktopControl=True");
        EditorApplication.Exit(0);
    }
}
