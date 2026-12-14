using System;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

// Opt-in serialized-resource probe. No Player, camera, GPU or desktop input.
public static class PrismHumanoidPoseRegression
{
    static bool enforce;
    public static void Validate()
    {
        enforce = true;
        try { Inspect(); Debug.Log("[PoseRegression] PASS originalGameAvatar=True bodyPose=True secondaryPreserved=True samples=6"); }
        finally { enforce = false; }
    }
    public static void Inspect()
    {
        var host = new GameObject("__HumanoidPoseRegression");
        var manager = host.AddComponent<BundleManager>();
        try
        {
            var db = host.AddComponent<CharacterDatabase>(); db.LoadIndex();
            var bodyEntry = db.AllEntries.Single(e => e.BundleName == "33TZR5EXE7ULKMYY4GCTHFZEEE");
            var bodyBundle = manager.LoadWithDeps(bodyEntry.BundleName);
            var prefab = bodyBundle.LoadAllAssets<GameObject>().First();
            var shared = manager.LoadWithDeps("E5GFYKJQRKVYDZE7DCWSCUTHBU").LoadAllAssets<Avatar>().First(a => a.isHuman);
            foreach (var pair in new[] {
                ("3FO2SCTHN4HDRGVFFBVKDU6G4I", "chara_initial_sitwavehands01_lp"),
                ("TMYZQI6TAPEPLMGFJESM3ASB3A", "chara_initial_run04_lp"),
                ("QMBZICCZPBSFEOK47R2ASUXF64", "019_FuySOS") })
            {
                var clip = manager.LoadOnly(pair.Item1).LoadAllAssets<AnimationClip>().Single(c => c.name.Equals(pair.Item2, StringComparison.OrdinalIgnoreCase));
                foreach (var useShared in new[] { false, true })
                {
                    var root = new GameObject("CharacterModel");
                    var body = UnityEngine.Object.Instantiate(prefab, root.transform); body.name = "Body";
                    foreach (var behaviour in body.GetComponentsInChildren<MonoBehaviour>(true)) if (behaviour != null) behaviour.enabled = false;
                    var hips = body.GetComponentsInChildren<Transform>(true).First(t => t.name == "Hips");
                    var avatar = useShared ? shared : (Avatar)typeof(CharacterLoader).GetMethod("BuildRuntimeHumanoidAvatar", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { root, hips });
                    var animator = root.AddComponent<Animator>(); animator.avatar = avatar; animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    animator.applyRootMotion = false; animator.Rebind(); animator.Update(0);
                    var graph = PlayableGraph.Create("PoseRegression"); graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
                    try
                    {
                        var playable = AnimationClipPlayable.Create(graph, clip); playable.SetApplyFootIK(false); playable.SetDuration(double.PositiveInfinity);
                        var output = AnimationPlayableOutput.Create(graph, "Body", animator); output.SetSourcePlayable(playable); graph.Play();
                        var head = animator.GetBoneTransform(HumanBodyBones.Head); var hand = animator.GetBoneTransform(HumanBodyBones.RightHand);
                        var previousHand = Vector3.zero; var movement = 0f;
                        for (var i = 0; i <= 12; i++)
                        {
                            playable.SetTime(clip.length * i / 13d); graph.Evaluate(0);
                            if (i > 0) movement += Vector3.Distance(previousHand, hand.position); previousHand = hand.position;
                            if (i == 0 || i == 6)
                                Debug.Log($"[PoseRegression] clip={clip.name} avatar={avatar.name} time={playable.GetTime():F3} hips={hips.position:F4} head={head.position:F4} bodyUp={(head.position-hips.position).normalized:F4} hand={hand.position:F4} modelQ={root.transform.rotation:F4}");
                            if (enforce && useShared && i == 0 && (head.position-hips.position).normalized.y < .9f)
                                throw new Exception("Game Avatar failed upright pose regression: " + clip.name);
                        }
                        Debug.Log($"[PoseRegression] motion clip={clip.name} shared={useShared} handTravel={movement:F4}");
                        if (enforce && useShared && movement < .01f) throw new Exception("Humanoid motion did not advance: " + clip.name);
                        var secondary = body.GetComponentsInChildren<Transform>(true).First(t => t.name == "Skirt_C_A0");
                        secondary.localRotation *= Quaternion.Euler(12, 3, -9);
                        var simulated = secondary.localRotation;
                        graph.Evaluate(0);
                        Debug.Log($"[PoseRegression] secondary clip={clip.name} shared={useShared} overwrittenAngle={Quaternion.Angle(simulated, secondary.localRotation):F4}");
                        if (enforce && useShared && Quaternion.Angle(simulated, secondary.localRotation) > .1f)
                            throw new Exception("Body sampling overwrote secondary bone: " + clip.name);
                    }
                    finally { if (graph.IsValid()) graph.Destroy(); UnityEngine.Object.DestroyImmediate(root); if (!useShared) UnityEngine.Object.DestroyImmediate(avatar); }
                }
            }
        }
        finally { manager.UnloadAll(); UnityEngine.Object.DestroyImmediate(host); }
    }
}
