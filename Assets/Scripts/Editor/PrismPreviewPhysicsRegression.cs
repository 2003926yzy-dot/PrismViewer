using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class PrismPreviewPhysicsRegression
{
    const string Pending = "Prism.PreviewPhysicsRegression.Pending";
    static PrismPreviewPhysicsRegression() => EditorApplication.playModeStateChanged += OnMode;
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
        MagicaClothRuntimeActivator.EnableGameActivation = true;
        Application.runInBackground = true;
        QualitySettings.vSyncCount = 0; Application.targetFrameRate = 60;
        var host = new GameObject("__PreviewPhysicsRegression");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>();
        host.AddComponent<CharacterLoader>(); host.AddComponent<AnimationPlayer>();
        host.AddComponent<PrismPreviewBeforePhysicsObservation>();
        host.AddComponent<PrismPreviewPhysicsObservation>();
    }
}

[DefaultExecutionOrder(8000)]
public sealed class PrismPreviewBeforePhysicsObservation : MonoBehaviour
{
    void LateUpdate() => GetComponent<PrismPreviewPhysicsObservation>().CaptureBeforeLatePlayer();
}

[DefaultExecutionOrder(20000)]
public sealed class PrismPreviewPhysicsObservation : MonoBehaviour
{
    Transform[] fallback = Array.Empty<Transform>(), hair = Array.Empty<Transform>();
    Quaternion[] before, previousHair;
    Quaternion[] previousSpring;
    Transform bodyHead;
    Vector3 beforeHead;
    bool sampling;
    float maxOverwrite, hairMotion, springMotion, bodyLateChange;
    int frames, magicaFrames;
    void OnDestroy() => MagicaCloth2.MagicaManager.OnPostSimulation -= SampleMagica;
    public void CaptureBeforeLatePlayer()
    {
        if (!sampling) return;
        for (var i = 0; i < fallback.Length; i++) before[i] = fallback[i].localRotation;
        beforeHead = bodyHead.position;
    }
    void LateUpdate()
    {
        if (!sampling) return;
        for (var i = 0; i < fallback.Length; i++)
        {
            maxOverwrite = Mathf.Max(maxOverwrite, Quaternion.Angle(before[i], fallback[i].localRotation));
            if (frames > 0) springMotion += Quaternion.Angle(previousSpring[i], fallback[i].localRotation);
            previousSpring[i] = fallback[i].localRotation;
        }
        bodyLateChange = Mathf.Max(bodyLateChange, Vector3.Distance(beforeHead, bodyHead.position));
        frames++;
    }
    void SampleMagica()
    {
        if (!sampling) return;
        for (var i = 0; i < hair.Length; i++)
        {
            if (magicaFrames > 0) hairMotion += Quaternion.Angle(previousHair[i], hair[i].localRotation);
            previousHair[i] = hair[i].localRotation;
        }
        magicaFrames++;
    }
    IEnumerator Start()
    {
        var db = CharacterDatabase.Instance; var loader = CharacterLoader.Instance;
        var deadline = Time.realtimeSinceStartupAsDouble + 100;
        while (!db.IsLoaded)
        {
            if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; }
            yield return null;
        }
        loader.SuspendSpringPhysicsRefresh();
        foreach (var bundle in new[] { "33TZR5EXE7ULKMYY4GCTHFZEEE", "O2JWFNARYNKO77PWJ7DCZIM7HQ", "YLPBEUOI6Q7AJAOCUQGCM3NQKI" })
        {
            var entry = db.AllEntries.Single(e => e.BundleName == bundle);
            yield return loader.PrefetchPartAsync(entry);
            if (bundle == "33TZR5EXE7ULKMYY4GCTHFZEEE") loader.LoadBody(entry);
            else if (bundle == "O2JWFNARYNKO77PWJ7DCZIM7HQ") loader.LoadHead(entry);
            else loader.LoadHair(entry);
            yield return null;
        }
        loader.ResumeSpringPhysicsRefresh();
        do
        {
            if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; }
            yield return null;
        } while (loader.IsSpringPhysicsRefreshPending || loader.CurrentModel.GetComponent<MagicaActivationRunner>() is { IsRunning: true });
        PrismGamePhysicsParameterRegression.ValidateModel(loader.CurrentModel);
        var expectFixed = Environment.GetCommandLineArgs().Contains("-prismExpectPreviewFixed");
        var restAnimator = loader.CurrentModel.GetComponent<Animator>();
        var armLine = restAnimator.GetBoneTransform(HumanBodyBones.RightHand).position - restAnimator.GetBoneTransform(HumanBodyBones.LeftHand).position;
        if (Mathf.Abs(armLine.normalized.x) < .99f)
        { Debug.LogError("[PreviewPhysicsRegression] Rest T-pose is no longer horizontal."); EditorApplication.Exit(1); yield break; }
        // Baseline isolates playback ordering from the separately proven Avatar bug.
        if (!expectFixed) loader.UseSharedGameHumanoidAvatarForLivePreview();
        var player = AnimationPlayer.Instance;
        player.PlayAsync("TMYZQI6TAPEPLMGFJESM3ASB3A", "chara_initial_run04_lp", true);
        while (player.CurrentClip == null)
        {
            if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; }
            yield return null;
        }
        var model = loader.CurrentModel; var animator = model.GetComponent<Animator>();
        bodyHead = animator.GetBoneTransform(HumanBodyBones.Head);
        var managed = MagicaClothRuntimeActivator.CollectManagedBones(model);
        var transforms = model.GetComponentsInChildren<Transform>(true);
        fallback = transforms.Where(t => t.name.StartsWith("Skirt_") && !managed.Contains(t)).ToArray();
        hair = transforms.Where(t => managed.Contains(t) && t.name.StartsWith("HAIR_")).ToArray();
        before = new Quaternion[fallback.Length]; previousSpring = new Quaternion[fallback.Length]; previousHair = new Quaternion[hair.Length];
        MagicaCloth2.MagicaManager.OnPostSimulation += SampleMagica;
        sampling = true;
        for (var i = 0; i < 120; i++) yield return null;
        sampling = false;
        var hips = animator.GetBoneTransform(HumanBodyBones.Hips); var head = animator.GetBoneTransform(HumanBodyBones.Head);
        var up = (head.position - hips.position).normalized;
        Debug.Log($"[PreviewPhysicsRegression] frames={frames} magicaFrames={magicaFrames} fallbackBones={fallback.Length} managedHairBones={hair.Length} maxLateOverwrite={maxOverwrite:F4} bodyChangeAfterSpring={bodyLateChange:F5} hairLocalTravel={hairMotion:F4} skirtLocalTravel={springMotion:F4} bodyUp={up:F4} avatar={animator.avatar.name} fixed={expectFixed}");
        if (expectFixed && (frames < 100 || magicaFrames < 100 || fallback.Length == 0 || hair.Length == 0 || maxOverwrite > .1f || bodyLateChange > .0001f || hairMotion < .5f || springMotion < .5f || up.y < .7f || animator.avatar.name != "New_animAvatar"))
        { Debug.LogError("[PreviewPhysicsRegression] FAIL"); EditorApplication.Exit(1); yield break; }
        Debug.Log("[PreviewPhysicsRegression] COMPLETE noPlayerLaunched=True noDesktopControl=True noGraphics=True");
        EditorApplication.Exit(0);
    }
}
