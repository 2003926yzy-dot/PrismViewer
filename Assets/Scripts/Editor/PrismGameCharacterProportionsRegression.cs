using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEngine;

public static class PrismGameCharacterProportionsRegression
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static void Call(CharacterLoader loader,string name) => typeof(CharacterLoader).GetMethod(name,Private).Invoke(loader,null);
    static void Near(Vector3 a,Vector3 b,string key)
    { if(Vector3.Distance(a,b)>.000005f) throw new InvalidOperationException($"{key}: {a:R} != {b:R}"); }
    public static void Validate()
    {
        var host=new GameObject("ProportionsFixture");
        try
        {
            var loader=host.AddComponent<CharacterLoader>();
            var root=new GameObject("Model"); root.transform.SetParent(host.transform,false);
            typeof(CharacterLoader).GetField("_modelRoot",Private).SetValue(loader,root);
            typeof(CharacterLoader).GetField("_currentCharacterId",Private).SetValue(loader,"18");
            var map=(Dictionary<string,Transform>)typeof(CharacterLoader).GetField("_boneMap",Private).GetValue(loader);
            Transform Bone(string name,Transform parent)
            { var t=new GameObject(name).transform; t.SetParent(parent,false); map[name]=t; return t; }
            var head=Bone("Head",root.transform); head.localPosition=Vector3.up;
            var arm=Bone("LeftArm",root.transform); Bone("LeftHand",arm);
            arm=Bone("RightArm",root.transform); Bone("RightHand",arm);
            var part=new GameObject("FacePart"); part.transform.SetParent(root.transform,false);
            var rig=new GameObject("FaceRig").transform; rig.SetParent(part.transform,false);
            var localHead=new GameObject("FaceHead").transform; localHead.SetParent(rig,false);
            var follower=part.AddComponent<PrismFaceRigFollower>(); follower.Configure(rig,localHead,head);
            typeof(CharacterLoader).GetField("_headInstance",Private).SetValue(loader,part);
            var p=PrismCharacterBodyParams.Get("18");
            if(!p.IsFromMaster) throw new InvalidOperationException("Missing original character master fixture");
            for(var i=0;i<3;++i)
            {
                Call(loader,"ApplyGameCharacterProportions");
                Near(root.transform.localScale,Vector3.one*p.Height,"absolute height");
                Near(head.localScale,Vector3.one*p.Head,"absolute head");
                Near(map["LeftHand"].lossyScale,Vector3.one*(p.Height*.95f*.9f),"hand collider scale chain");
                Near(rig.lossyScale,Vector3.one*(p.Height*p.Head),"detached face collider scale");
            }
            Call(loader,"RestoreCharacterProportionsForBinding");
            Near(root.transform.localScale,Vector3.one,"unscaled assembly height");
            Near(head.localScale,Vector3.one,"unscaled bindpose head");
            Near(rig.lossyScale,Vector3.one,"unscaled face bindpose");
            for(var i=0;i<3;++i)
            {
                Call(loader,"ApplyGameCharacterProportions");
                head.localRotation=Quaternion.Euler(i*17,i*11,0);
                follower.ApplyNow();
                Near(rig.lossyScale,Vector3.one*(p.Height*p.Head),"animated face scale drift");
            }
            Call(loader,"RestoreCharacterProportionsForBinding");
        }
        finally { UnityEngine.Object.DestroyImmediate(host); }
        Debug.Log("[GameCharacterProportions] PASS masterHeightHead=True arm=.95 hand=.9 faceScaleFollows=True repeatedApplyNoDrift=True restBindingUnscaled=True");
    }

    public static void ValidateModel(CharacterLoader loader)
    {
        var root=loader.CurrentModel;
        var p=PrismCharacterBodyParams.Get(loader.CurrentCharacterId);
        if(!p.IsFromMaster) throw new InvalidOperationException("No master for loaded character");
        var map=(Dictionary<string,Transform>)typeof(CharacterLoader).GetField("_boneMap",Private).GetValue(loader);
        Near(root.transform.localScale,Vector3.one*p.Height,"live model height");
        foreach(var name in new[]{"Head","LeftArm","RightArm","LeftHand","RightHand"})
        {
            var factor=name=="Head" ? p.Head : name.EndsWith("Arm",StringComparison.Ordinal) ? .95f : .9f;
            Near(map[name].localScale,Vector3.one*factor,"live "+name);
        }
    }
}

// Opt-in integration guard: checks AFTER ordinary animation and physics, not
// just immediately after loading. Never included in the standalone Player.
public sealed class PrismGameProportionsObservation : MonoBehaviour
{
    int checks;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Boot()
    {
        if(Environment.GetCommandLineArgs().Contains("-prismCheckProportions"))
            new GameObject("__ProportionGuard").AddComponent<PrismGameProportionsObservation>();
    }
    void OnEnable() => MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate+=Observe;
    void OnDisable() => MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate-=Observe;
    void Observe()
    {
        var l=CharacterLoader.Instance;
        if(l==null || l.CurrentModel==null || l.CurrentHead==null || l.IsSpringPhysicsRefreshPending ||
            l.CurrentModel.GetComponent<MagicaActivationRunner>() is {IsRunning:true}) return;
        try
        {
            PrismGameCharacterProportionsRegression.ValidateModel(l);
            if(++checks%120==0) Debug.Log($"[GameProportionsGuard] PASS frames={checks} animationActive={AnimationPlayer.Instance!=null && AnimationPlayer.Instance.IsPreviewActive}");
        }
        catch(Exception ex) { Debug.LogException(ex); UnityEditor.EditorApplication.Exit(1); }
    }
}
