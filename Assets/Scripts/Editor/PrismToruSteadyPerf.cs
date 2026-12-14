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
public static class PrismToruSteadyPerf
{
    const string Pending="Prism.ToruSteadyPerf";
    static PrismToruSteadyPerf()=>EditorApplication.playModeStateChanged+=OnMode;
    public static void Run()
    {
        SessionState.SetBool(Pending,true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    static void OnMode(PlayModeStateChange state)
    {
        if(state!=PlayModeStateChange.EnteredPlayMode||!SessionState.GetBool(Pending,false))return;
        SessionState.SetBool(Pending,false);
        Application.runInBackground=true;Application.targetFrameRate=60;QualitySettings.vSyncCount=0;
        MagicaClothRuntimeActivator.EnableGameActivation=!Environment.GetCommandLineArgs().Contains("-prismSpringAllFallback");
        var host=new GameObject("__ToruSteadyPerf");
        host.AddComponent<BundleManager>();host.AddComponent<CharacterDatabase>();host.AddComponent<CharacterLoader>();
        host.AddComponent<AnimationPlayer>();host.AddComponent<ViewerUI>();host.AddComponent<PrismToruSteadyObservation>();
    }
}

[DefaultExecutionOrder(28000)]
public sealed class PrismToruSteadyObservation:MonoBehaviour
{
    const BindingFlags Private=BindingFlags.NonPublic|BindingFlags.Instance;
    readonly List<double> frame=new(),springTime=new(),nativeTime=new(),renderTime=new();
    int steps,springFrames;bool measuring;double previous,nativeStarted,renderStarted;Camera probeCamera;
    static string Stats(List<double> values)
    {
        if(values.Count==0)return "n=0";
        var sorted=values.OrderBy(v=>v).ToArray();
        return $"n={values.Count},mean={values.Average():F3},p95={sorted[(int)((sorted.Length-1)*.95)]:F3},max={sorted.Last():F3}";
    }
    IEnumerator Start()
    {
        var ui=GetComponent<ViewerUI>();var loader=CharacterLoader.Instance;var player=AnimationPlayer.Instance;
        var go=new GameObject("OffscreenSteadyCamera");go.tag="MainCamera";probeCamera=go.AddComponent<Camera>();
        probeCamera.transform.position=new Vector3(0,1.1f,3);probeCamera.transform.LookAt(new Vector3(0,.8f,0));
        probeCamera.nearClipPlane=.05f;probeCamera.farClipPlane=30;probeCamera.fieldOfView=32;
        probeCamera.targetTexture=new RenderTexture(1600,900,24,RenderTextureFormat.ARGB32);probeCamera.targetTexture.Create();
        var light=new GameObject("SteadyLight").AddComponent<Light>();light.type=LightType.Directional;light.transform.rotation=Quaternion.Euler(45,-30,0);
        var deadline=Time.realtimeSinceStartupAsDouble+180;
        while(!(bool)typeof(ViewerUI).GetField("_dbReady",Private).GetValue(ui))
        {if(Time.realtimeSinceStartupAsDouble>deadline){EditorApplication.Exit(1);yield break;}yield return null;}
        typeof(ViewerUI).GetField("_selectedChar",Private).SetValue(ui,"20");MagicaClothRuntimeActivator.CurrentCharacterId="20";
        typeof(ViewerUI).GetMethod("RefreshParts",Private).Invoke(ui,null);
        do {yield return null;if(Time.realtimeSinceStartupAsDouble>deadline){EditorApplication.Exit(1);yield break;}}
        while((bool)typeof(ViewerUI).GetProperty("IsCharacterLoadPending",Private).GetValue(ui)||loader.IsSpringPhysicsRefreshPending||loader.CurrentModel.GetComponent<MagicaActivationRunner>() is {IsRunning:true});
        var spring=loader.CurrentModel.GetComponent<SimpleSpringBonePhysics>();
        if(Environment.GetCommandLineArgs().Contains("-prismCheckSpringCache"))
        {
            var passed=true;
            try{PrismSpringCacheRegression.Validate(spring);}
            catch(Exception ex){Debug.LogException(ex);passed=false;}
            if(!passed){EditorApplication.Exit(1);yield break;}
        }
        if(Environment.GetCommandLineArgs().Contains("-prismSpringCacheOnly"))
        {Debug.Log("[ToruSteady] CACHE_ONLY COMPLETE");EditorApplication.Exit(0);yield break;}
        SimpleSpringBonePhysics.SimulationFrameMeasured+=Spring;
        MagicaCloth2.MagicaManager.OnPreSimulation+=PreNative;MagicaCloth2.MagicaManager.OnPostSimulation+=PostNative;
        RenderPipelineManager.beginCameraRendering+=BeginRender;RenderPipelineManager.endCameraRendering+=EndRender;
        Debug.Log($"[ToruSteady] START segments={spring.SegmentCount} resolution=1600x900 physics=True shadows={PrismCharSelfShadow.Enabled}");
        foreach(var motion in new[]{"idle","run"})
        {
            if(motion=="run")
            {
                player.PlayAsync("T5BFAV3CJDVTX5HDEFWG2YJKXA","chara_initial_run05_lp",true);
                while(player.CurrentClip==null){if(Time.realtimeSinceStartupAsDouble>deadline){EditorApplication.Exit(1);yield break;}yield return null;}
            }
            foreach(var mode in new[]{"all","no-spring","no-shadow","no-ui"})
            {
                spring.enabled=mode!="no-spring";PrismCharSelfShadow.Enabled=mode!="no-shadow";ui.enabled=mode!="no-ui";
                for(var i=0;i<45;i++)yield return null;
                frame.Clear();springTime.Clear();nativeTime.Clear();renderTime.Clear();steps=springFrames=0;previous=Time.realtimeSinceStartupAsDouble;
                var gc=GC.CollectionCount(0);measuring=true;
                for(var i=0;i<180;i++)yield return null;
                measuring=false;
                Debug.Log($"[ToruSteady] motion={motion} mode={mode} frame=[{Stats(frame)}] spring=[{Stats(springTime)}] native=[{Stats(nativeTime)}] render=[{Stats(renderTime)}] steps={steps} springFrames={springFrames} gc={GC.CollectionCount(0)-gc}");
            }
        }
        Debug.Log("[ToruSteady] COMPLETE noDesktopControl=True diagnosticOnly=True");EditorApplication.Exit(0);
    }
    void Update()
    {if(!measuring)return;var now=Time.realtimeSinceStartupAsDouble;frame.Add((now-previous)*1000);previous=now;}
    void Spring(double milliseconds,int count){if(measuring){springTime.Add(milliseconds);steps+=count;springFrames++;}}
    void PreNative(){nativeStarted=Time.realtimeSinceStartupAsDouble;}
    void PostNative(){if(measuring)nativeTime.Add((Time.realtimeSinceStartupAsDouble-nativeStarted)*1000);}
    void BeginRender(ScriptableRenderContext context,Camera cam){if(cam==probeCamera)renderStarted=Time.realtimeSinceStartupAsDouble;}
    void EndRender(ScriptableRenderContext context,Camera cam){if(measuring&&cam==probeCamera)renderTime.Add((Time.realtimeSinceStartupAsDouble-renderStarted)*1000);}
    void OnDestroy()
    {
        SimpleSpringBonePhysics.SimulationFrameMeasured-=Spring;
        MagicaCloth2.MagicaManager.OnPreSimulation-=PreNative;MagicaCloth2.MagicaManager.OnPostSimulation-=PostNative;
        RenderPipelineManager.beginCameraRendering-=BeginRender;RenderPipelineManager.endCameraRendering-=EndRender;
    }
}
