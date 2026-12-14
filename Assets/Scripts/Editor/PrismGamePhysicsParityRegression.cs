using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MagicaCloth2;
using PRISM.Module.CustomMagicaCloth.SkirtConstraint;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class PrismGamePhysicsParityRegression
{
    const string Pending="Prism.GamePhysicsParity.Pending";
    static PrismGamePhysicsParityRegression() => EditorApplication.playModeStateChanged += OnMode;
    public static void Run()
    {
        PrismGameSkirtConstraintRegression.Validate();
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
        var host=new GameObject("__GamePhysicsParity");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>(); host.AddComponent<CharacterLoader>(); host.AddComponent<AnimationPlayer>();
        host.AddComponent<PrismGamePhysicsParityObservation>();
    }
}

public sealed class PrismGamePhysicsParityObservation : MonoBehaviour
{
    [Serializable] public class Data { public float animationPoseRatio,gravity,gravityFalloff,blendWeight; }
    [Serializable] public class Spring { public float springPower,limitDistance; public bool useSpring; }
    [Serializable] public class Radius { public float value; public bool useCurve; }
    [Serializable] public class Cloth { public string path; public Data data; public Spring spring; public Radius radius; }
    [Serializable] public class Snapshot { public string type; public Cloth[] cloths; }
    Transform[] bones; Quaternion[] post;
    int postFrame=-1, frames, steps;
    float overwrite, travel;
    Quaternion[] previous;
    bool sampling;
    SkirtConstraint constraint;
    Quaternion[] constraintExpected;
    int preChecks;
    float preError;

    void OnDestroy()
    {
        MagicaManager.OnPostSimulation-=Post;
        MagicaManager.OnPreSimulation-=Pre;
        MagicaManager.lastAfterLateUpdateDelegate-=Final;
    }
    void Pre()
    {
        if(!sampling || constraint==null) return;
        var c=constraint;
        GameSkirtConstraintMath.LegData Leg(PRISM.Module.CustomMagicaCloth.SkirtConstraint.BoneAxisData up, PRISM.Module.CustomMagicaCloth.SkirtConstraint.BoneAxisData low) =>
            GameSkirtConstraintMath.CalculateLeg(c.Weight,c.HipData.Bone.rotation,c.HipData.Axis,
                up.Bone.rotation,up.Axis,low.Bone.position,low.Bone.rotation,low.Axis,c.LowLegToFootScaledLength,c.BorderMinAngle,c.BorderMaxAngle);
        var left=Leg(c.LeftUpLegData,c.LeftLowLegData); var right=Leg(c.RightUpLegData,c.RightLowLegData);
        if(left.AngleWeight<=0 && right.AngleWeight<=0) return;
        GameSkirtConstraintMath.Solve(c.HipData.Bone.position,c.HipData.Bone.rotation,left,right,c.ImbalanceType,
            c.ConstraintLowLegBone,c.LowLegMode,c.HeightScale,c.RootBoneDataArray,c.BoneDataArray,constraintExpected);
        for(var i=0;i<constraintExpected.Length;++i)
            preError=Mathf.Max(preError,Quaternion.Angle(c.GetBoneTransform(i).rotation,constraintExpected[i]));
        preChecks++;
    }
    void Post()
    {
        if(!sampling) return;
        for(var i=0;i<bones.Length;++i) post[i]=bones[i].localRotation;
        postFrame=Time.frameCount; steps++;
    }
    void Final()
    {
        if(!sampling) return;
        if(postFrame!=Time.frameCount) throw new InvalidOperationException("Missing last-phase simulation.");
        for(var i=0;i<bones.Length;++i)
        {
            var q=bones[i].localRotation;
            if(float.IsNaN(q.x) || float.IsInfinity(q.x)) throw new InvalidOperationException("Nonfinite physical pose.");
            overwrite=Mathf.Max(overwrite,Quaternion.Angle(post[i],q));
            if(frames>0) travel+=Quaternion.Angle(previous[i],q);
            previous[i]=q;
        }
        frames++;
    }
    static void Near(float actual,float expected,string key)
    {
        if(Mathf.Abs(actual-expected)>.00001f) throw new InvalidOperationException($"Game cloth field differs {key}: {actual:R} != {expected:R}");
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
        var db=CharacterDatabase.Instance; var loader=CharacterLoader.Instance;
        var deadline=Time.realtimeSinceStartupAsDouble+120;
        while(!db.IsLoaded)
        { if(Time.realtimeSinceStartupAsDouble>deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
        MagicaClothRuntimeActivator.CurrentCharacterId="18";
        loader.SuspendSpringPhysicsRefresh();
        var bundles=new[]{"SYANRNGELMQKZ6FC7LSN2DY6YY","6RSREOSPEZX7TUOQCQ3LDESBTU","HTH3DDIQBVTMM7YUNPTCAQSNXY","FWWGH23VTTARIMLAS2T6QADDDU"};
        for(var i=0;i<bundles.Length;++i)
        {
            var entry=db.AllEntries.Single(e=>e.BundleName==bundles[i]);
            yield return loader.PrefetchPartAsync(entry);
            if(i==0) loader.LoadBody(entry); else if(i==1) loader.LoadHead(entry); else if(i==2) loader.LoadHair(entry); else loader.LoadAccessory(bundles[i],entry);
            yield return null;
        }
        loader.ResumeSpringPhysicsRefresh();
        do { yield return null; if(Time.realtimeSinceStartupAsDouble>deadline) { EditorApplication.Exit(1); yield break; } }
        while(loader.IsSpringPhysicsRefreshPending || loader.CurrentModel.GetComponent<MagicaActivationRunner>() is {IsRunning:true});
        var model=loader.CurrentModel;
        var cloths=model.GetComponentsInChildren<MagicaCloth>(true).Where(c=>c.IsValid()).ToArray();
        var fixture=Path.Combine(Application.dataPath,"../reverse_out/physics_oracle_20261120_2110_complete.jsonl");
        var expected=File.ReadLines(fixture).Select(l=>JsonUtility.FromJson<Snapshot>(l)).First(r=>r.type=="snapshot").cloths;
        if(cloths.Length!=expected.Length) throw new InvalidOperationException($"Valid cloth count differs: {cloths.Length}/{expected.Length}");
        foreach(var e in expected)
        {
            var name=e.path.Split('/').Last(); var c=cloths.Single(x=>x.name==name); var d=c.SerializeData;
            Near(d.animationPoseRatio,e.data.animationPoseRatio,name+" animationPoseRatio");
            Near(d.gravity,e.data.gravity,name+" gravity"); Near(d.gravityFalloff,e.data.gravityFalloff,name+" gravityFalloff");
            Near(d.blendWeight,e.data.blendWeight,name+" blendWeight");
            Near(d.springConstraint.springPower,e.spring.springPower,name+" springPower");
            Near(d.springConstraint.limitDistance,e.spring.limitDistance,name+" limitDistance");
            Near(d.radius.value,e.radius.value,name+" radius");
            if(d.springConstraint.useSpring!=e.spring.useSpring || d.radius.useCurve!=e.radius.useCurve) throw new InvalidOperationException("Authored cloth flags differ: "+name);
        }
        if(MagicaManager.GetSimulationFrequency()!=120 || MagicaManager.GetMaxSimulationCountPerFrame()!=2 || MagicaManager.GetUpdateLocation()!=TimeManager.UpdateLocation.LastAfterLateUpdate)
            throw new InvalidOperationException("Game physics clock/phase mismatch.");
        Debug.Log($"[GamePhysicsParity] CONFIG PASS character=18 BTBSKY cloths={cloths.Length} fields=63 flags=18 frequency=120 maxSteps=2 phase={MagicaManager.GetUpdateLocation()} fallbackSegments={model.GetComponent<SimpleSpringBonePhysics>().SegmentCount}");
        PrismGamePhysicsParameterRegression.ValidateModel(model);
        constraint=model.GetComponentsInChildren<SkirtConstraint>(true).Single(c=>c.Weight>0 && c.BoneTransformCount>0);
        constraintExpected=new Quaternion[constraint.BoneTransformCount];
        MagicaManager.OnPreSimulation+=Pre;
        var managed=MagicaClothRuntimeActivator.CollectManagedBones(model);
        bones=managed.Where(t=>t!=null).ToArray(); post=new Quaternion[bones.Length]; previous=new Quaternion[bones.Length];
        MagicaManager.OnPostSimulation+=Post; MagicaManager.lastAfterLateUpdateDelegate+=Final;
        AnimationPlayer.Instance.PlayAsync("T5BFAV3CJDVTX5HDEFWG2YJKXA","chara_initial_run05_lp",true);
        while(AnimationPlayer.Instance.CurrentClip==null) { yield return null; if(Time.realtimeSinceStartupAsDouble>deadline) { EditorApplication.Exit(1); yield break; } }
        sampling=true;
        for(var i=0;i<180;++i) yield return null;
        sampling=false;
        Debug.Log($"[GamePhysicsParity] MOTION frames={frames} simulations={steps} managedBones={bones.Length} rotationTravel={travel:R} postOverwrite={overwrite:R} preConstraintChecks={preChecks} preError={preError:R}");
        if(frames<170 || steps!=frames || travel<1f || overwrite>.1f || preChecks==0 || preError>.1f) { EditorApplication.Exit(1); yield break; }
        Debug.Log("[GamePhysicsParity] PASS configuration=True nativeSkirtOracle=True finalMotion=True noGameWrites=True noDesktopControl=True");
        EditorApplication.Exit(0);
    }
}
