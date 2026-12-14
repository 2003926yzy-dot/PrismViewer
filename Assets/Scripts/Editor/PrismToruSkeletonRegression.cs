using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

[InitializeOnLoad]
public static class PrismToruSkeletonRegression
{
    const string Pending="Prism.ToruSkeleton.Pending";
    static PrismToruSkeletonRegression()=>EditorApplication.playModeStateChanged+=OnMode;
    public static void Run()
    {
        SessionState.SetBool(Pending,true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    static void OnMode(PlayModeStateChange state)
    {
        if(state!=PlayModeStateChange.EnteredPlayMode||!SessionState.GetBool(Pending,false))return;
        SessionState.SetBool(Pending,false); MagicaClothRuntimeActivator.EnableGameActivation=true;
        Application.runInBackground=true;Application.targetFrameRate=60;QualitySettings.vSyncCount=0;
        var host=new GameObject("__ToruSkeletonRegression");
        host.AddComponent<BundleManager>();host.AddComponent<CharacterDatabase>();host.AddComponent<CharacterLoader>();
        host.AddComponent<AnimationPlayer>();host.AddComponent<ViewerUI>();host.AddComponent<PrismToruSkeletonObservation>();
    }
}

[DefaultExecutionOrder(27000)]
public sealed class PrismToruSkeletonObservation:MonoBehaviour
{
    const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
    const string Folder=@"C:\Users\Akuuus\Desktop\PrismViewer_logs\ToruSkeleton20261119";
    Camera cam;RenderTexture target;GameObject model;
    Transform[] bones;HashSet<Transform> managed;
    readonly Dictionary<Transform,Quaternion> rest=new(),previous=new();
    readonly Dictionary<Transform,float> travel=new(),swing=new();
    readonly Dictionary<Transform,Quaternion> finalPrevious=new();
    readonly Dictionary<Transform,float> finalTravel=new(),finalSwing=new();
    readonly Dictionary<Transform,float> maxStep=new(),settledStep=new(),directionSwing=new();
    readonly Dictionary<Transform,Vector3> referenceDirection=new();
    bool sample;int frames;string phase,captureName;
    IEnumerator Start()
    {
        var ui=GetComponent<ViewerUI>();var loader=CharacterLoader.Instance;var player=AnimationPlayer.Instance;
        var go=new GameObject("OffscreenToruSkeletonCamera");go.tag="MainCamera";
        cam=go.AddComponent<Camera>();cam.orthographic=true;cam.orthographicSize=.95f;cam.nearClipPlane=.05f;cam.farClipPlane=20;
        cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=new Color(.25f,.25f,.25f);cam.allowHDR=false;
        cam.transform.position=new Vector3(1.5f,1.15f,3);cam.transform.LookAt(new Vector3(0,.85f,0));
        target=new RenderTexture(640,768,24,RenderTextureFormat.ARGB32);target.Create();cam.targetTexture=target;
        var light=new GameObject("OffscreenLight").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1;light.transform.rotation=Quaternion.Euler(45,-30,0);
        var deadline=Time.realtimeSinceStartupAsDouble+150;
        while(!(bool)typeof(ViewerUI).GetField("_dbReady",Private).GetValue(ui))
        {if(Time.realtimeSinceStartupAsDouble>deadline){EditorApplication.Exit(1);yield break;}yield return null;}
        typeof(ViewerUI).GetField("_selectedChar",Private).SetValue(ui,"20");MagicaClothRuntimeActivator.CurrentCharacterId="20";
        typeof(ViewerUI).GetMethod("RefreshParts",Private).Invoke(ui,null);
        do {yield return null;if(Time.realtimeSinceStartupAsDouble>deadline){EditorApplication.Exit(1);yield break;}}
        while((bool)typeof(ViewerUI).GetProperty("IsCharacterLoadPending",Private).GetValue(ui)||loader.IsSpringPhysicsRefreshPending||loader.CurrentModel.GetComponent<MagicaActivationRunner>() is {IsRunning:true});
        ui.enabled=false;model=loader.CurrentModel;managed=MagicaClothRuntimeActivator.CollectManagedBones(model);
        bones=model.GetComponentsInChildren<SkinnedMeshRenderer>(true).SelectMany(r=>r.bones).Where(t=>t!=null&&(t.name.StartsWith("HAIR_")||t.name.StartsWith("Skirt_"))).Distinct().ToArray();
        foreach(var t in bones)rest[t]=t.localRotation;
        foreach(var t in bones)
            if(t.childCount>0)referenceDirection[t]=t.GetChild(0).localPosition.normalized;
        foreach(var skin in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var weighted=new HashSet<int>();
            if(skin.sharedMesh==null||!skin.sharedMesh.isReadable)continue;
            foreach(var w in skin.sharedMesh.boneWeights)
            {if(w.weight0>0)weighted.Add(w.boneIndex0);if(w.weight1>0)weighted.Add(w.boneIndex1);if(w.weight2>0)weighted.Add(w.boneIndex2);if(w.weight3>0)weighted.Add(w.boneIndex3);}
            var skinBones=skin.bones;
            Debug.Log($"[ToruSkeletonWeights] skin={skin.name} dynamic={string.Join("|",weighted.Where(i=>i<skinBones.Length&&skinBones[i]!=null&&bones.Contains(skinBones[i])).Select(i=>skinBones[i].name))}");
        }
        var spring=model.GetComponent<SimpleSpringBonePhysics>();
        Debug.Log($"[ToruSkeleton] bones={bones.Length} managed={managed.Count} springSegments={spring.SegmentCount} suspended={spring.PartLoadingSuspended}");
        Debug.Log("[ToruSkeleton] fallback="+string.Join("\n",spring.DescribeSwaySegmentTuning(50)));
        RenderPipelineManager.endCameraRendering+=Capture;
        var phases=new List<(string,string,string)>{("idle","",""),("normal","YFUNT35MZ5SLANV6VCE2EH2UAU","Mot_026TwinkW_UCS_99_02_01"),("reported","6NYTEJUWQDIV4TE2VPBPFO7Q2E","MotSD_jisyuren_vocal_support_A"),("run","T5BFAV3CJDVTX5HDEFWG2YJKXA","chara_initial_run05_lp")};
        if(Environment.GetCommandLineArgs().Contains("-prismToruPhysicsTransitions"))
        {phases.Add(("normal-again","YFUNT35MZ5SLANV6VCE2EH2UAU","Mot_026TwinkW_UCS_99_02_01"));phases.Add(("run-again","T5BFAV3CJDVTX5HDEFWG2YJKXA","chara_initial_run05_lp"));}
        foreach(var clip in phases)
        {
            phase=clip.Item1;
            var expectRejected=phase=="reported"&&Environment.GetCommandLineArgs().Contains("-prismExpectSDGuard");
            var preceding=player.CurrentClip;
            if(!expectRejected)player.Stop();
            if(clip.Item2!="")
            {
                player.PlayAsync(clip.Item2,clip.Item3,true);
                if(expectRejected)
                {
                    if(preceding==null||player.CurrentClip!=preceding||!player.IsPreviewActive||player.LastPlaybackError==null||!player.LastPlaybackError.Contains("SD"))
                    {Debug.LogError("[ToruSkeleton] SD rejection altered the preceding normal animation");EditorApplication.Exit(1);yield break;}
                    for(var i=0;i<10;i++)yield return null;
                    Debug.Log("[ToruSkeleton] SD_GUARD PASS source=MotSD_jisyuren_vocal_support_A normalGraphPreserved=True");
                    continue;
                }
                while(player.CurrentClip==null){if(Time.realtimeSinceStartupAsDouble>deadline){EditorApplication.Exit(1);yield break;}yield return null;}
                if(Environment.GetCommandLineArgs().Contains("-prismExpectPhysicsReset"))ValidateFallbackReset(loader,spring);
                var valid=MagicaClothRuntimeActivator.WakeValidCloths(model);
                var reset=model.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true).Count(c=>c.IsValid()&&MagicaCloth2.MagicaManager.Team.GetTeamDataRef(c.Process.TeamId).IsReset);
                Debug.Log($"[ToruPhysicsReset] phase={phase} valid={valid} resetRequests={reset}");
                if(Environment.GetCommandLineArgs().Contains("-prismExpectPhysicsReset")&&(valid==0||reset!=valid))
                {Debug.LogError("[ToruPhysicsReset] FAIL native reset was not requested");EditorApplication.Exit(1);yield break;}
            }
            frames=0;previous.Clear();finalPrevious.Clear();foreach(var t in bones){travel[t]=0;swing[t]=0;finalTravel[t]=0;finalSwing[t]=0;maxStep[t]=0;settledStep[t]=0;directionSwing[t]=0;}
            sample=true;
            var steps=Environment.GetCommandLineArgs().Contains("-prismToruSkeletonQuick")?240:600;
            for(var i=0;i<steps;i++)
            {
                if(i==0||i==120||i==300||i==590) captureName=phase+"-"+i;
                yield return null;
            }
            sample=false;
            var animator=model.GetComponent<Animator>();var hips=animator.GetBoneTransform(HumanBodyBones.Hips);var head=animator.GetBoneTransform(HumanBodyBones.Head);
            Debug.Log($"[ToruSkeleton] phase={phase} frames={frames} bodyUp={(head.position-hips.position).normalized.ToString("F4")} clip={player.CurrentClip?.name}");
            foreach(var t in bones)Debug.Log($"[ToruSkeletonBone] phase={phase} bone={t.name} managed={managed.Contains(t)} swing={swing[t]:F3} travel={travel[t]:F3} finalSwing={finalSwing[t]:F3} finalTravel={finalTravel[t]:F3} maxStep={maxStep[t]:F3} settledStep={settledStep[t]:F3} directionSwing={directionSwing[t]:F3} local={t.localRotation.ToString("F5")}");
        }
        RenderPipelineManager.endCameraRendering-=Capture;
        Debug.Log("[ToruSkeleton] COMPLETE graphics=True noDesktopControl=True");EditorApplication.Exit(0);
    }
    static void ValidateFallbackReset(CharacterLoader loader,SimpleSpringBonePhysics spring)
    {
        var segments=(IEnumerable)typeof(SimpleSpringBonePhysics).GetField("segments",Private).GetValue(spring);
        var entries=segments.Cast<object>().ToArray();
        if(entries.Length==0)throw new Exception("Toru fixture has no fallback waist-cloth chains");
        var managed=MagicaClothRuntimeActivator.CollectManagedBones(loader.CurrentModel);
        foreach(var entry in entries)
        {
            var type=entry.GetType();var bone=(Transform)type.GetField("bone").GetValue(entry);
            if(managed.Contains(bone))throw new Exception("Spring and Magica double-drive "+bone.name);
            var bind=(Quaternion)type.GetField("bindLocalRotation").GetValue(entry);
            bone.localRotation=bind*Quaternion.Euler(35,15,20);
        }
        loader.WakePhysicsAfterAnimationStart();
        float maxAngle=0,maxTip=0;
        foreach(var entry in entries)
        {
            var type=entry.GetType();var bone=(Transform)type.GetField("bone").GetValue(entry);
            var bind=(Quaternion)type.GetField("bindLocalRotation").GetValue(entry);
            var offset=(Vector3)type.GetField("childLocalOffset").GetValue(entry);
            var tip=(Vector3)type.GetField("tip").GetValue(entry);
            maxAngle=Mathf.Max(maxAngle,Quaternion.Angle(bind,bone.localRotation));
            maxTip=Mathf.Max(maxTip,Vector3.Distance(tip,bone.TransformPoint(offset)));
        }
        if(maxAngle>.01f||maxTip>.00001f)throw new Exception($"Fallback inherited deformed state: {maxAngle}/{maxTip}");
        Debug.Log($"[ToruPhysicsReset] fallback PASS segments={entries.Length} bindError={maxAngle:F6} tipError={maxTip:F8} doubleDrive=False");
    }
    void LateUpdate()
    {
        if(!sample)return;
        foreach(var t in bones)
        {
            if(previous.TryGetValue(t,out var old))travel[t]+=Quaternion.Angle(old,t.localRotation);
            previous[t]=t.localRotation;swing[t]=Mathf.Max(swing[t],Quaternion.Angle(rest[t],t.localRotation));
        }
        frames++;
    }
    void Capture(ScriptableRenderContext context,Camera camera)
    {
        if(camera!=cam)return;
        if(sample) foreach(var t in bones)
        {
            if(finalPrevious.TryGetValue(t,out var oldRotation))
            {var angle=Quaternion.Angle(oldRotation,t.localRotation);finalTravel[t]+=angle;maxStep[t]=Mathf.Max(maxStep[t],angle);if(frames>60)settledStep[t]=Mathf.Max(settledStep[t],angle);}
            finalPrevious[t]=t.localRotation;finalSwing[t]=Mathf.Max(finalSwing[t],Quaternion.Angle(rest[t],t.localRotation));
            if(referenceDirection.TryGetValue(t,out var dir))directionSwing[t]=Mathf.Max(directionSwing[t],Vector3.Angle(rest[t]*dir,t.localRotation*dir));
        }
        if(captureName==null)return;
        var old=RenderTexture.active;var tex=new Texture2D(640,768,TextureFormat.RGBA32,false);
        try
        {
            RenderTexture.active=target;tex.ReadPixels(new Rect(0,0,640,768),0,0);tex.Apply();
            var pixels=tex.GetPixels32();for(var y=0;y<384;y++)for(var x=0;x<640;x++)
            {var a=y*640+x;var b=(767-y)*640+x;var p=pixels[a];pixels[a]=pixels[b];pixels[b]=p;}
            tex.SetPixels32(pixels);tex.Apply();System.IO.Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(Folder,captureName+".png"),tex.EncodeToPNG());
            Debug.Log("[ToruSkeleton] capture="+captureName);captureName=null;
        }
        finally{RenderTexture.active=old;DestroyImmediate(tex);}
    }
}
