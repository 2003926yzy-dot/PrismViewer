using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MagicaCloth2;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Diagnostic only. Replays captured world-space animator inputs without
// retargeting. By default particle velocities/history are NOT imported. The
// optional bounded solver-state fixture imports two teams only. Differences
// remain observations, not proof that a particular solver parameter is wrong.
[InitializeOnLoad]
public static class PrismGamePhysicsMotionReplay
{
    const string Pending="Prism.GamePhysicsMotionReplay.Pending";
    static PrismGamePhysicsMotionReplay() => EditorApplication.playModeStateChanged+=OnMode;
    public static void Run()
    {
        PrismGameRootStiffnessRegression.Validate();
        PrismGameAngleRestorationRegression.Validate();
        SessionState.SetBool(Pending,true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    static void OnMode(PlayModeStateChange state)
    {
        if(state!=PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Pending,false)) return;
        SessionState.SetBool(Pending,false);
        MagicaClothRuntimeActivator.EnableGameActivation=true;
        Application.runInBackground=true; QualitySettings.vSyncCount=0; Application.targetFrameRate=60;
        var host=new GameObject("__GamePhysicsMotionReplay");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>(); host.AddComponent<CharacterLoader>();
        host.AddComponent<PrismGamePhysicsMotionReplayObservation>();
    }
}

public sealed class PrismGamePhysicsMotionReplayObservation : MonoBehaviour
{
    [Serializable] public class Pose { public Vector3 p,w; public Quaternion q,r; }
    [Serializable] public class Track { public string cloth,path; }
    [Serializable] public class Ready { public string type,model; public string[] body; public Track[] tracks; public Vector3 modelScale; }
    [Serializable] public class Frame { public string type; public int index,frame; public float dt,smoothDt,timeScale; public Pose root; public Pose[] body,before,after; public PrismPhysicsSolverStateSeed.Snapshot solverBefore,solverAfter; }
    sealed class ErrorStats { public int n; public double angles,positions; public float maxAngle,maxPosition; }
    readonly Dictionary<string,ErrorStats> errors=new();
    readonly Dictionary<string,ErrorStats> beforeErrors=new();
    readonly Dictionary<string,ErrorStats> beforeWorldErrors=new();
    readonly Dictionary<string,ErrorStats> directionErrors=new();
    Ready ready; Frame[] frames; Transform[] body,tracks; Transform model;
    int replayIndex=-120, observations; bool sampling;
    float inputPositionError,inputRotationError,deltaError;
    PrismPhysicsSolverStateSeed stateSeed;

    void OnDestroy()
    {
        MagicaManager.afterLateUpdateDelegate-=Input;
        MagicaManager.lastAfterLateUpdateDelegate-=Output;
        Time.captureDeltaTime=0;
    }
    static string Name(string path) => path.Substring(path.LastIndexOf('/')+1);
    void Input()
    {
        if(!sampling || replayIndex>=frames.Length) return;
        var f=frames[Mathf.Max(0,replayIndex)];
        model.SetPositionAndRotation(f.root.w,f.root.r);
        for(var i=0;i<body.Length;++i)
        {
            body[i].SetPositionAndRotation(f.body[i].w,f.body[i].r);
            inputPositionError=Mathf.Max(inputPositionError,Vector3.Distance(body[i].position,f.body[i].w));
            inputRotationError=Mathf.Max(inputRotationError,Quaternion.Angle(body[i].rotation,f.body[i].r));
        }
        // This diagnostic overwrites body inputs after normal LateUpdate.
        // Refresh detached facial collider rigs too, otherwise the test itself
        // introduces a one-frame stale head collider not present in playback.
        foreach(var follower in model.GetComponentsInChildren<PrismFaceRigFollower>(true))
            if(follower.enabled) follower.ApplyNow();
        foreach(var follower in model.GetComponentsInChildren<PrismHairRigFollower>(true))
            if(follower.enabled) follower.ApplyNow();
        if(stateSeed!=null && (replayIndex==0 || stateSeed.EachFrame))
        {
            try { stateSeed.Apply(f.solverBefore); }
            catch(Exception ex) { sampling=false; Debug.LogException(ex); EditorApplication.Exit(1); return; }
        }
        if(replayIndex>=0)
        for(var i=0;i<tracks.Length;++i)
        {
            var key=ready.tracks[i].cloth;
            if(!beforeErrors.TryGetValue(key,out var s)) beforeErrors[key]=s=new ErrorStats();
            var angle=Quaternion.Angle(tracks[i].localRotation,f.before[i].q);
            var distance=Vector3.Distance(tracks[i].position,f.before[i].w);
            s.n++; s.angles+=angle*angle; s.positions+=distance*distance;
            s.maxAngle=Mathf.Max(s.maxAngle,angle); s.maxPosition=Mathf.Max(s.maxPosition,distance);
            if(!beforeWorldErrors.TryGetValue(key,out var world)) beforeWorldErrors[key]=world=new ErrorStats();
            var worldAngle=Quaternion.Angle(tracks[i].rotation,f.before[i].r);
            world.n++; world.angles+=(double)worldAngle*worldAngle; world.maxAngle=Mathf.Max(world.maxAngle,worldAngle);
        }
        if(replayIndex==0)
        {
            for(var i=0;i<tracks.Length;++i)
                Debug.Log($"[GamePhysicsMotionReplay] binding bone={tracks[i].name} sourceLocal={f.before[i].p:R} viewerLocal={tracks[i].localPosition:R} viewerScale={tracks[i].lossyScale:R} parent={tracks[i].parent.name} parentLocal={tracks[i].parent.localPosition:R}");
            var ia=Array.FindIndex(ready.tracks,t=>Name(t.path)=="HAIR_Front_C_A0");
            var ib=Array.FindIndex(ready.tracks,t=>Name(t.path)=="HAIR_Front_L_B0");
            if(ia>=0 && ib>=0)
                Debug.Log($"[GamePhysicsMotionReplay] siblingScale source={Vector3.Distance(f.before[ia].w,f.before[ib].w)/Vector3.Distance(f.before[ia].p,f.before[ib].p):R} viewer={tracks[ia].lossyScale:R}");
        }
        if(replayIndex>=0) deltaError=Mathf.Max(deltaError,Mathf.Abs(Time.deltaTime-f.dt));
    }
    void Output()
    {
        if(!sampling || replayIndex>=frames.Length) return;
        if(replayIndex>=0)
        {
            var f=frames[replayIndex];
            if(stateSeed!=null)
            {
                try { stateSeed.CompareOutput(f.solverAfter); }
                catch(Exception ex) { sampling=false; Debug.LogException(ex); EditorApplication.Exit(1); return; }
            }
            for(var i=0;i<tracks.Length;++i)
            {
                var key=ready.tracks[i].cloth;
                if(stateSeed!=null && !stateSeed.IsSelected(key)) continue;
                if(!errors.TryGetValue(key,out var s)) errors[key]=s=new ErrorStats();
                var angle=Quaternion.Angle(tracks[i].localRotation,f.after[i].q);
                var distance=Vector3.Distance(tracks[i].position,f.after[i].w);
                s.n++; s.angles+=angle*angle; s.positions+=distance*distance;
                s.maxAngle=Mathf.Max(s.maxAngle,angle); s.maxPosition=Mathf.Max(s.maxPosition,distance);
                if(i+1<tracks.Length && tracks[i+1].parent==tracks[i])
                {
                    var actualDirection=tracks[i+1].position-tracks[i].position;
                    var expectedDirection=f.after[i+1].w-f.after[i].w;
                    if(actualDirection.sqrMagnitude>1e-10f && expectedDirection.sqrMagnitude>1e-10f)
                    {
                        if(!directionErrors.TryGetValue(key,out var direction)) directionErrors[key]=direction=new ErrorStats();
                        var swing=Vector3.Angle(actualDirection,expectedDirection);
                        var worldRotation=Quaternion.Angle(tracks[i].rotation,f.after[i].r);
                        direction.n++; direction.angles+=(double)swing*swing; direction.positions+=(double)worldRotation*worldRotation;
                        direction.maxAngle=Mathf.Max(direction.maxAngle,swing); direction.maxPosition=Mathf.Max(direction.maxPosition,worldRotation);
                    }
                }
            }
            observations++;
        }
        replayIndex++;
        if(replayIndex<frames.Length) Time.captureDeltaTime=frames[Mathf.Max(0,replayIndex)].dt;
    }
    IEnumerator Start()
    {
        var routine=Run();
        while(true)
        {
            bool next=false; object current=null; Exception failure=null;
            try { next=routine.MoveNext(); if(next) current=routine.Current; }
            catch(Exception ex) { failure=ex; }
            if(failure!=null) { Debug.LogException(failure); EditorApplication.Exit(1); yield break; }
            if(!next) yield break;
            yield return current;
        }
    }
    IEnumerator Run()
    {
        var stateArg=Environment.GetCommandLineArgs().FirstOrDefault(a=>a.StartsWith("-prismReplaySolverState=",StringComparison.Ordinal));
        var file=stateArg==null ? Path.Combine(Application.dataPath,"../reverse_out/physics_motion_20261121_12.jsonl") : stateArg.Substring("-prismReplaySolverState=".Length);
        var rows=File.ReadAllLines(file);
        ready=rows.Select(JsonUtility.FromJson<Ready>).First(r=>r.type=="motion-ready");
        frames=rows.Select(JsonUtility.FromJson<Frame>).Where(r=>r.type=="motion-frame").ToArray();
        if(ready.body.Length<18 || (stateArg==null ? frames.Length!=90 : frames.Length<1 || frames.Length>12) || frames.Any(f=>f.body.Length!=ready.body.Length || f.after.Length!=ready.tracks.Length))
            throw new InvalidOperationException("Incomplete motion fixture");
        var db=CharacterDatabase.Instance; var loader=CharacterLoader.Instance;
        var deadline=Time.realtimeSinceStartupAsDouble+120;
        while(!db.IsLoaded) { yield return null; if(Time.realtimeSinceStartupAsDouble>deadline) throw new TimeoutException("Database"); }
        MagicaClothRuntimeActivator.CurrentCharacterId="18";
        loader.SuspendSpringPhysicsRefresh();
        var bundles=new[]{"NZUZ7OCEJ7N2HNEWYV7YUN5XWI","6RSREOSPEZX7TUOQCQ3LDESBTU","HTH3DDIQBVTMM7YUNPTCAQSNXY"};
        for(var i=0;i<bundles.Length;++i)
        {
            var entry=db.AllEntries.Single(e=>e.BundleName==bundles[i]);
            yield return loader.PrefetchPartAsync(entry);
            if(i==0) loader.LoadBody(entry); else if(i==1) loader.LoadHead(entry); else loader.LoadHair(entry);
            yield return null;
        }
        loader.ResumeSpringPhysicsRefresh();
        do { yield return null; if(Time.realtimeSinceStartupAsDouble>deadline) throw new TimeoutException("Cloth activation"); }
        while(loader.IsSpringPhysicsRefreshPending || loader.CurrentModel.GetComponent<MagicaActivationRunner>() is {IsRunning:true});
        model=loader.CurrentModel.transform; model.localScale=ready.modelScale;
        var cloths=model.GetComponentsInChildren<MagicaCloth>(true).Where(c=>c.IsValid()).ToArray();
        if(cloths.Length!=8) throw new InvalidOperationException($"18PL01 native cloth count {cloths.Length}/8");
        foreach(var c in cloths) c.SerializeData.cullingSettings.cameraCullingMode=CullingSettings.CameraCullingMode.Off;
        var hip=cloths.Single(c=>c.name=="Skirt").SerializeData.rootBones[0];
        while(hip!=null && hip.name!="Hips") hip=hip.parent;
        if(hip==null) throw new InvalidOperationException("Missing cloth-owned canonical hips");
        body=ready.body.Select(path=>{
            var n=Name(path);
            if(n=="root") return hip.parent;
            var index=path.IndexOf("/Hips/",StringComparison.Ordinal);
            return n=="Hips" ? hip : index<0 ? null : hip.Find(path.Substring(index+6));
        }).ToArray();
        if(body.Any(t=>t==null)) throw new InvalidOperationException("Missing canonical input bone");
        if(Environment.GetCommandLineArgs().Contains("-prismReplayHeadScale"))
        {
            var head=body[Array.FindIndex(ready.body,p=>Name(p)=="Head")];
            head.localScale=Vector3.one*PrismCharacterBodyParams.Get("18").Head;
            foreach(var c in cloths) c.ResetCloth(false);
            Debug.Log($"[GamePhysicsMotionReplay] diagnosticOnly masterHeadScale={head.localScale:R} noRuntimeLoaderChanges=True");
        }
        var managed=MagicaClothRuntimeActivator.CollectManagedBones(model.gameObject);
        tracks=ready.tracks.Select(t=>managed.Single(b=>b.name==Name(t.path))).ToArray();
        if(model.GetComponent<SimpleSpringBonePhysics>().SegmentCount!=0) throw new InvalidOperationException("Unexpected fallback ownership in 18PL01");
        var details=Environment.GetCommandLineArgs().FirstOrDefault(a=>a.StartsWith("-prismClothDetails=",StringComparison.Ordinal));
        if(details!=null) PrismGameClothDetailsComparison.Log(model.gameObject,details.Substring("-prismClothDetails=".Length));
        if(stateArg!=null)
        {
            var schemaArg=Environment.GetCommandLineArgs().Single(a=>a.StartsWith("-prismSolverSchema=",StringComparison.Ordinal));
            stateSeed=new PrismPhysicsSolverStateSeed(file,schemaArg.Substring("-prismSolverSchema=".Length),cloths,Environment.GetCommandLineArgs().Contains("-prismSeedSolverEachFrame"));
            replayIndex=0;
        }
        Debug.Log($"[GamePhysicsMotionReplay] fixture=18/18PL01/019_FuySOS inputBones={body.Length} outputBones={tracks.Length} frames={frames.Length} validCloths={cloths.Length} initialParticleStateImported={stateSeed!=null} warmupHeldFrames={(stateSeed==null ? 120 : 0)}");
        MagicaManager.afterLateUpdateDelegate+=Input; MagicaManager.lastAfterLateUpdateDelegate+=Output;
        Time.captureDeltaTime=frames[0].dt;
        yield return null;
        sampling=true;
        while(replayIndex<frames.Length) { yield return null; if(Time.realtimeSinceStartupAsDouble>deadline) throw new TimeoutException("Replay"); }
        sampling=false;
        Debug.Log($"[GamePhysicsMotionReplay] inputs maxPosition={inputPositionError:R}m maxRotation={inputRotationError:R}deg maxDt={deltaError:R}s observations={observations}");
        foreach(var pair in errors)
        {
            var s=pair.Value;
            Debug.Log($"[GamePhysicsMotionReplay] cloth={pair.Key} samples={s.n} rotationRms={Math.Sqrt(s.angles/s.n):F6}deg max={s.maxAngle:F6}deg worldPositionRms={Math.Sqrt(s.positions/s.n):F6}m max={s.maxPosition:F6}m");
        }
        foreach(var pair in beforeErrors)
        {
            var s=pair.Value;
            Debug.Log($"[GamePhysicsMotionReplay] before cloth={pair.Key} rotationRms={Math.Sqrt(s.angles/s.n):F6}deg worldPositionRms={Math.Sqrt(s.positions/s.n):F6}m max={s.maxPosition:F6}m");
        }
        foreach(var pair in beforeWorldErrors)
            Debug.Log($"[GamePhysicsMotionReplay] beforeWorld cloth={pair.Key} rotationRms={Math.Sqrt(pair.Value.angles/pair.Value.n):R}deg max={pair.Value.maxAngle:R}deg");
        stateSeed?.LogComparison();
        foreach(var pair in directionErrors)
            Debug.Log($"[GamePhysicsMotionReplay] orientation cloth={pair.Key} samples={pair.Value.n} segmentDirectionRms={Math.Sqrt(pair.Value.angles/pair.Value.n):R}deg worldRotationRms={Math.Sqrt(pair.Value.positions/pair.Value.n):R}deg maxDirection={pair.Value.maxAngle:R}deg maxRotation={pair.Value.maxPosition:R}deg");
        if(observations!=frames.Length || inputPositionError>.00001f || inputRotationError>.1f || deltaError>.00001f)
            throw new InvalidOperationException("Replay did not preserve the captured driving pose/time step");
        Debug.Log($"[GamePhysicsMotionReplay] OBSERVATION COMPLETE fullParityProven=False stateSeeded={stateSeed!=null} otherTeamsSeeded=False");
        EditorApplication.Exit(0);
    }
}
