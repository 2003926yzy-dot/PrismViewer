using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

public static class PrismHairRigBindingRegression
{
    const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    static void Near(Vector3 a,Vector3 b,string message)
    {if(Vector3.Distance(a,b)>1e-5f)throw new InvalidOperationException(message+": "+a+" != "+b);}
    public static void Validate()
    {
        var host=new GameObject("__HairRigBindingRegression"); Mesh mesh=null;
        try
        {
            Transform Child(string name,Transform parent)
            {var t=new GameObject(name).transform;t.SetParent(parent,false);return t;}
            var loader=host.AddComponent<CharacterLoader>();
            var model=Child("CharacterModel",host.transform);var body=Child("Body",model);
            var head=Child("Head",body);head.localPosition=Vector3.up;
            var incompatible=Child("HAIR",head);incompatible.localRotation=Quaternion.Euler(120,0,0);
            var hair=Child("Hair",model);var group=Child("hair_boneGp",hair);
            var own=Child("HAIR",group);own.localPosition=new Vector3(0,1.1f,0);
            var dynamic=Child("HAIR_A0",own);dynamic.localPosition=Vector3.up*.1f;
            var geo=Child("hair_geoGp",hair);var skin=Child("frontHair",geo).gameObject.AddComponent<SkinnedMeshRenderer>();
            mesh=new Mesh{vertices=new[]{new Vector3(-.1f,1.1f,0),new Vector3(.1f,1.1f,0),new Vector3(0,1.2f,0)},triangles=new[]{0,1,2}};
            mesh.boneWeights=new[]{new BoneWeight{boneIndex0=0,weight0=1},new BoneWeight{boneIndex0=0,weight0=1},new BoneWeight{boneIndex0=1,weight0=1}};
            mesh.bindposes=new[]{own.worldToLocalMatrix*skin.transform.localToWorldMatrix,dynamic.worldToLocalMatrix*skin.transform.localToWorldMatrix};
            skin.sharedMesh=mesh;skin.bones=new[]{own,dynamic};skin.rootBone=own;
            typeof(CharacterLoader).GetField("_modelRoot",Private).SetValue(loader,model.gameObject);
            typeof(CharacterLoader).GetField("_bodyInstance",Private).SetValue(loader,body.gameObject);
            typeof(CharacterLoader).GetField("_hairInstance",Private).SetValue(loader,hair.gameObject);
            typeof(CharacterLoader).GetField("_skeletonRoot",Private).SetValue(loader,body);
            var map=(Dictionary<string,Transform>)typeof(CharacterLoader).GetField("_boneMap",Private).GetValue(loader);
            map["Head"]=head;map["HAIR"]=incompatible;
            typeof(CharacterLoader).GetMethod("AttachToSkeleton",Private).Invoke(loader,
                new object[]{hair.gameObject,false,true,false,null,null,false,false,false});
            typeof(CharacterLoader).GetMethod("RestoreHairOriginalBoneBindings",Private).Invoke(loader,new object[]{hair.gameObject});
            if(skin.bones[0]!=own || skin.bones[1]!=dynamic || skin.rootBone!=own || skin.sharedMesh!=mesh || own.parent!=group)
                throw new InvalidOperationException("Hair skin/rig identity or authored mesh changed");
            var follower=hair.GetComponent<PrismHairRigFollower>();
            if(follower==null || follower.LocalBones.Contains(geo) || follower.LocalBones.Contains(hair))
                throw new InvalidOperationException("Hair helper/container mistaken for a skin bone");
            Near(own.position,new Vector3(0,1.1f,0),"authored rest");Near(geo.position,Vector3.zero,"geometry must not follow twice");
            head.localRotation=Quaternion.Euler(0,35,0);follower.ApplyNow();
            Near(own.position,head.TransformPoint(new Vector3(0,.1f,0)),"head-driven anchor");
            Near(dynamic.localPosition,Vector3.up*.1f,"physics child untouched");
            if(Quaternion.Angle(own.rotation,head.rotation)>.01f)throw new InvalidOperationException("Costume HAIR axes leaked into the local rig");
            var bodyRestInverse=Matrix4x4.TRS(Vector3.up,Quaternion.identity,Vector3.one).inverse;
            follower.Configure(head,bodyRestInverse);
            if(Quaternion.Angle(own.rotation,head.rotation)>.01f)throw new InvalidOperationException("Loading during animation baked the current pose into the rest offset");
            head.localRotation=Quaternion.identity;
            for(int i=0;i<4;++i){follower.Configure(head);Near(own.position,new Vector3(0,1.1f,0),"rebind must not accumulate animation");}
            model.localScale=Vector3.one*1.12f;head.localScale=Vector3.one*.97f;follower.ApplyNow();
            Near(own.lossyScale,Vector3.one*(1.12f*.97f),"head/master scale propagation");
            Debug.Log("[HairRigBindingRegression] PASS incompatible120Degrees=True authoredMeshPreserved=True ownSkinPhysicsRig=True helperNamesExcluded=True motion=True animatedLoad=True repeatedRebind=True scale=True");
        }
        finally {UnityEngine.Object.DestroyImmediate(host);if(mesh!=null)UnityEngine.Object.DestroyImmediate(mesh);}
    }
}
