using System;
using System.Collections;
using System.Linq;
using UnityEditor;
using UnityEngine;

public static class PrismFaceRebindRegression
{
    public static void Validate()
    {
        var host = new GameObject("__FaceBindingContract");
        try
        {
            var a = new GameObject("oldHead").transform; a.SetParent(host.transform,false); a.position=new Vector3(0,1.3f,0); a.rotation=Quaternion.Euler(70,0,90);
            var b = new GameObject("newHead").transform; b.SetParent(host.transform,false); b.position=new Vector3(.1f,1.6f,.2f); b.rotation=a.rotation;
            var rig = new GameObject("faceRig").transform; rig.SetParent(host.transform,false); rig.position=new Vector3(0,.2f,0);
            var face = new GameObject("faceHead").transform; face.SetParent(rig,false); face.localPosition=new Vector3(0,1.1f,0);
            var follower = host.AddComponent<PrismFaceRigFollower>(); follower.Configure(rig,face,a);
            var rest = a.InverseTransformPoint(face.position); var rot=Quaternion.Inverse(a.rotation)*face.rotation;
            for (var i=0;i<4;i++)
            {
                a.rotation*=Quaternion.Euler(12,18,3); follower.ApplyNow(); follower.Configure(rig,face,b);
                if (Vector3.Distance(b.InverseTransformPoint(face.position),rest)>.0001f || Quaternion.Angle(Quaternion.Inverse(b.rotation)*face.rotation,rot)>.1f)
                    throw new Exception("Retained rig recalibrated from an animated pose");
                var temp=a; a=b; b=temp;
            }
            Debug.Log("[FaceBindingContract] PASS retainedRig=True restOffsetStable=True replacementHeadFollowed=True");
        }
        finally { UnityEngine.Object.DestroyImmediate(host); }
    }
    public static IEnumerator RunLoaded()
    {
        var loader = CharacterLoader.Instance; var player = AnimationPlayer.Instance;
        var oldHead = loader.CurrentHead;
        var face = oldHead.GetComponentsInChildren<Transform>(true).First(t => t.name == "face_boneGp").GetComponentsInChildren<Transform>(true).First(t => t.name == "Head");
        var body = loader.CurrentModel.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
        var restPos = body.InverseTransformPoint(face.position);
        var restRot = Quaternion.Inverse(body.rotation) * face.rotation;
        var enforce = Environment.GetCommandLineArgs().Contains("-prismExpectFaceRebindFixed");
        float maxAngle = 0, maxDistance = 0;
        foreach (var bundle in new[] { "33TZR5EXE7ULKMYY4GCTHFZEEE", "2NIFPVV4SMAZQ2DHA6T2VVYHWQ", "33TZR5EXE7ULKMYY4GCTHFZEEE" })
        {
            var entry = CharacterDatabase.Instance.AllEntries.Single(e => e.BundleName == bundle);
            yield return loader.PrefetchPartAsync(entry);
            player.Play("5YB3JKGZD6YTDHELVWOGMJ3NXM", "900_DressO_03_Cute_01_pose.anim", true);
            player.BeginExternalBakeCapture(loader.CurrentModel);
            player.EvaluateExternalBakeSample(5);
            player.EndExternalBakeCapture();
            // Retain the same head while replacing the body, as the real outfit loader does.
            loader.LoadBody(entry);
            for (var i = 0; i < 4; i++) yield return null;
            body = loader.CurrentModel.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
            var distance = Vector3.Distance(body.InverseTransformPoint(face.position),restPos);
            var angle = Quaternion.Angle(Quaternion.Inverse(body.rotation)*face.rotation,restRot);
            maxAngle = Mathf.Max(maxAngle,angle); maxDistance = Mathf.Max(maxDistance,distance);
            Debug.Log($"[FaceRebind] body={bundle} sameHead={loader.CurrentHead == oldHead} follower={oldHead.GetComponent<PrismFaceRigFollower>()?.enabled} graphActive={player.IsPreviewActive} distance={distance:F6} angle={angle:F4}");
            if (enforce && (loader.CurrentHead != oldHead || player.IsPreviewActive || distance > .0001f || angle > .1f))
            { Debug.LogError("[FaceRebind] FAIL retained face changed rest attachment or old graph survived"); EditorApplication.Exit(1); yield break; }
            player.Stop();
        }
        Debug.Log($"[FaceRebind] COMPLETE fixed={enforce} maxDistance={maxDistance:F6} maxAngle={maxAngle:F4} noDesktopControl=True");
        EditorApplication.Exit(0);
    }
}
