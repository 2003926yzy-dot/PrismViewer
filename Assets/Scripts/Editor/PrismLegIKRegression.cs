using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class PrismLegIKRegression
{
    const string Pending = "Prism.LegIKRegression.Pending";
    static PrismLegIKRegression() => EditorApplication.playModeStateChanged += OnMode;
    public static void Validate()
    {
        var host = new GameObject("__LegIKTargetValidation");
        var manager = host.AddComponent<BundleManager>();
        try
        {
            var avatar = manager.LoadWithDeps("E5GFYKJQRKVYDZE7DCWSCUTHBU").LoadAllAssets<Avatar>().First(a => a.isHuman);
            var model = new GameObject("Actor"); model.transform.SetParent(host.transform, false);
            model.AddComponent<Animator>().avatar = avatar;
            var evt = model.AddComponent<PRISM.HumanoidIKEvent>();
            var shell = Target("__PrismPreviewFootIKTarget", model.transform);
            evt.IkTarget = shell;
            for (var repeat = 0; repeat < 3; repeat++)
            {
                if (evt.ConfigureForPreview(model) || evt.IsPreviewActive || evt.HasRealGameTarget || evt.ConfigureForBake(model))
                    throw new Exception("Synthetic target activated preview/export IK.");
                // Includes the already-cached target path, not just discovery.
                evt.IkTarget = shell;
            }
            var real = Target("HumanoidIKTarget_01", host.transform);
            evt.IkTarget = shell;
            if (!evt.ConfigureForPreview(model) || evt.IkTarget != real || !evt.IsPreviewActive || !evt.HasRealGameTarget || !evt.ConfigureForBake(model))
                throw new Exception("Authored scene target was not preserved.");
            if (!evt.EnsurePreviewFootTargets(model) || evt.IkTarget != real)
                throw new Exception("Compatibility helper replaced an authored target.");
            real.WeightFootL = 0;
            if (evt.ConfigureForPreview(model) || evt.IsPreviewActive)
                throw new Exception("Inactive real target fell back to a synthetic target.");
            Debug.Log("[LegIKTargetValidation] PASS cached/discovered synthetic targets rejected; authored scene target preserved; preview/export consistent");
        }
        finally { manager.UnloadAll(); UnityEngine.Object.DestroyImmediate(host); }
    }
    static PRISM.HumanoidIKTarget Target(string name, Transform parent)
    {
        var go = new GameObject(name); go.transform.SetParent(parent, false);
        var target = go.AddComponent<PRISM.HumanoidIKTarget>();
        var goal = new GameObject("LeftFootGoal"); goal.transform.SetParent(go.transform, false);
        var serialized = new SerializedObject(target);
        serialized.FindProperty("targetTransformFootL").objectReferenceValue = goal.transform;
        serialized.ApplyModifiedPropertiesWithoutUndo(); target.WeightFootL = .85f;
        return target;
    }
    public static void Run()
    {
        SessionState.SetBool(Pending, true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    static void OnMode(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Pending, false)) return;
        SessionState.SetBool(Pending, false);
        Application.runInBackground = true;
        var host = new GameObject("__LegIKRegression");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>();
        host.AddComponent<CharacterLoader>(); host.AddComponent<AnimationPlayer>();
        host.AddComponent<PrismLegIKObservation>();
    }
}

public sealed class PrismLegIKObservation : MonoBehaviour
{
    static readonly HumanBodyBones[] Bones = { HumanBodyBones.Hips, HumanBodyBones.LeftUpperLeg,
        HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes,
        HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot, HumanBodyBones.RightToes };
    readonly struct Pose
    {
        public readonly Vector3 p; public readonly Quaternion q;
        public Pose(Transform t) { p = t.localPosition; q = t.localRotation; }
    }
    IEnumerator Start()
    {
        var loader = CharacterLoader.Instance; var db = CharacterDatabase.Instance;
        var deadline = Time.realtimeSinceStartupAsDouble + 100;
        while (!db.IsLoaded)
        { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
        loader.SuspendSpringPhysicsRefresh();
        var body = db.AllEntries.Single(e => e.BundleName == "2NIFPVV4SMAZQ2DHA6T2VVYHWQ");
        yield return loader.PrefetchPartAsync(body); loader.LoadBody(body);
        var model = loader.CurrentModel; var player = AnimationPlayer.Instance;
        player.PreviewFootStabilizer = false; // isolate leg solving, not root translation
        var enforce = Environment.GetCommandLineArgs().Contains("-prismExpectLegIKFixed");
        try
        {
            foreach (var clip in new[] {
                ("NK3X3DLLHEQFIKBQII7EMS5DWQ", "chara_initial_run03_lp"),
                ("T5BFAV3CJDVTX5HDEFWG2YJKXA", "chara_initial_run05_lp"),
                ("3MOZTXB7V6UQ5HBHKSNCMT6Y6A", "motion02_surprise_in_mirror") })
            {
                player.Stop();
                var old = model.GetComponent<PRISM.HumanoidIKEvent>();
                if (old != null) { old.DisablePreview(); old.IkTarget = null; }
                var shell = model.transform.Find("__PrismPreviewFootIKTarget");
                if (shell != null) DestroyImmediate(shell.gameObject);
                var cold = Sample(player, model, clip.Item1, clip.Item2, out var coldActive);
                for (var repeat = 1; repeat <= 3; repeat++)
                {
                    var warm = Sample(player, model, clip.Item1, clip.Item2, out var warmActive);
                    float maxAngle = 0, maxDistance = 0;
                    for (var i = 0; i < cold.Count; i++)
                    {
                        maxAngle = Mathf.Max(maxAngle, Quaternion.Angle(cold[i].q, warm[i].q));
                        maxDistance = Mathf.Max(maxDistance, Vector3.Distance(cold[i].p, warm[i].p));
                    }
                    Debug.Log($"[LegIKRegression] clip={clip.Item2} repeat={repeat} coldIK={coldActive} warmIK={warmActive} maxLegAngle={maxAngle:F4} maxLegDistance={maxDistance:F6} samples={cold.Count}");
                    if (enforce && (coldActive || warmActive || maxAngle > .1f || maxDistance > .0001f))
                        throw new Exception("Leg pose changed after reselecting a standalone clip: " + clip.Item2);
                }
            }
            Debug.Log($"[LegIKRegression] COMPLETE fixed={enforce} noPlayerLaunched=True noDesktopControl=True");
            EditorApplication.Exit(0);
        }
        catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
    }
    static List<Pose> Sample(AnimationPlayer player, GameObject model, string bundle, string name, out bool active)
    {
        player.Play(bundle, name, true);
        if (player.CurrentClip == null || player.CurrentClip.name != name || !player.BeginExternalBakeCapture(model))
            throw new Exception("Cannot sample " + name);
        var animator = model.GetComponent<Animator>();
        active = model.GetComponent<PRISM.HumanoidIKEvent>()?.IsPreviewActive == true;
        var result = new List<Pose>();
        for (var i = 0; i < 13; i++)
        {
            player.EvaluateExternalBakeSample(player.CurrentClip.length * i / 13f);
            foreach (var bone in Bones)
            {
                var t = animator.GetBoneTransform(bone);
                if (t == null) throw new Exception("Missing " + bone);
                result.Add(new Pose(t));
            }
        }
        player.EndExternalBakeCapture();
        return result;
    }
}
