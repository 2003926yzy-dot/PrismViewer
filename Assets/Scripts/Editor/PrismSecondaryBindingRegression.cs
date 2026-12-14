using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class PrismSecondaryBindingRegression
{
    const string Pending = "Prism.SecondaryBindingRegression.Pending";
    static PrismSecondaryBindingRegression() => EditorApplication.playModeStateChanged += OnMode;
    public static void Run()
    {
        Validate();
        SessionState.SetBool(Pending, true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    public static void Validate()
    {
        foreach (var cap in new[] { -1, 0, 1, 3 })
            foreach (var point in new[] { 1, 2, 4 })
                foreach (var angle in new[] { 0f, 30f, 60f, 90f, 120f, 179f })
                {
                    var source = Quaternion.AngleAxis(angle, Vector3.forward) * Vector3.up;
                    var actual = Vector3.Angle(Vector3.up, PrismSwayAngleConstraint.Apply(Vector3.up, source, point, cap));
                    var expected = point <= cap && angle > 60 ? 60f + (angle - 60f) * .5f : angle;
                    if (Mathf.Abs(actual - expected) > .002f)
                        throw new Exception($"Sway point-index constraint: {cap}/{point}/{angle}: {actual} != {expected}");
                }
        Debug.Log("[SecondaryBindingRegression] PASS 72 native point-index/60-degree/half-excess cases");
        var model = new GameObject("__DetachedAccessoryBinding");
        try
        {
            Transform Child(string name, Transform parent)
            { var t = new GameObject(name).transform; t.SetParent(parent, false); return t; }
            var head = Child("Head", model.transform);
            var part = Child("Accessory_fixture", model.transform);
            var controller = Child("acce_Earbob_L_A0", Child("MagicaClothGroup", part));
            var root = Child("acce", head);
            var live = Child("acce_Earbob_L_A0", root);
            var tip = Child("acce_Earbob_L_Aend", live);
            var skin = Child("ear", part).gameObject.AddComponent<SkinnedMeshRenderer>();
            skin.bones = new[] { root, live };
            var map = MagicaClothRuntimeActivator.BuildTransformNameMap(model, controller);
            if (map[live.name] != live || map[tip.name] != tip)
                throw new Exception("Detached accessory was mapped to a same-name controller shell.");
        }
        finally { UnityEngine.Object.DestroyImmediate(model); }
        Debug.Log("[SecondaryBindingRegression] PASS detached skin-bone identity beats same-name controller");
    }
    static void OnMode(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Pending, false)) return;
        SessionState.SetBool(Pending, false);
        MagicaClothRuntimeActivator.EnableGameActivation = true;
        Application.runInBackground = true;
        QualitySettings.vSyncCount = 0; Application.targetFrameRate = 60;
        Time.captureDeltaTime = 1f / 60f;
        var host = new GameObject("__SecondaryBindingRegression");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>();
        host.AddComponent<CharacterLoader>(); host.AddComponent<AnimationPlayer>();
        host.AddComponent<PrismSecondaryBindingObservation>();
    }
}

[DefaultExecutionOrder(22000)]
public sealed class PrismSecondaryBindingObservation : MonoBehaviour
{
    readonly Dictionary<Transform, Quaternion> previous = new(), post = new();
    readonly Dictionary<Transform, float> travel = new(), postTravel = new(), overwritten = new();
    readonly Dictionary<Transform, Quaternion> finalPrevious = new(), restRotations = new();
    readonly Dictionary<Transform, float> finalTravel = new(), maxRestSwing = new();
    HashSet<Transform> managed;
    readonly Dictionary<Transform, Vector3> accessoryRest = new();
    Transform head;
    GameObject model;
    Transform[] observed;
    bool sampling;
    int frames, postFrames, finalFrames, lastPostFrame = -1;
    float maxAccessoryDrift, maxFinalOverwrite;
    bool skinningChecked;
    double clockRealStart, clockRealElapsed, clockPrevious, clockElapsed, maxClockError;
    readonly System.Reflection.MethodInfo previewTime = typeof(AnimationPlayer).GetMethod("GetCurrentPreviewTime", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
    void OnDestroy()
    {
        MagicaCloth2.MagicaManager.OnPostSimulation -= SamplePost;
        MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate -= SampleFinal;
    }
    static string Path(Transform t) => t == null ? "<null>" : AnimationUtility.CalculateTransformPath(t, null);
    void SamplePost()
    {
        if (!sampling) return;
        foreach (var bone in observed)
        {
            if (post.TryGetValue(bone, out var old)) postTravel[bone] += Quaternion.Angle(old, bone.localRotation);
            post[bone] = bone.localRotation;
        }
        postFrames++;
        lastPostFrame = Time.frameCount;
    }
    void LateUpdate()
    {
        if (!sampling) return;
        foreach (var bone in observed)
        {
            if (previous.TryGetValue(bone, out var old)) travel[bone] += Quaternion.Angle(old, bone.localRotation);
            previous[bone] = bone.localRotation;
            if (post.TryGetValue(bone, out var solved)) overwritten[bone] = Mathf.Max(overwritten[bone], Quaternion.Angle(solved, bone.localRotation));
        }
        foreach (var pair in accessoryRest)
            maxAccessoryDrift = Mathf.Max(maxAccessoryDrift, Vector3.Distance(pair.Value, head.InverseTransformPoint(pair.Key.position)));
        frames++;
    }
    void SampleFinal()
    {
        if (!sampling) return;
        var bodyTime = (double)previewTime.Invoke(AnimationPlayer.Instance, null);
        var now = Time.realtimeSinceStartupAsDouble;
        if (finalFrames == 0) { clockRealStart = now; clockPrevious = bodyTime; }
        else
        {
            var delta = bodyTime - clockPrevious;
            if (delta < 0) delta += AnimationPlayer.Instance.CurrentClip.length;
            clockElapsed += delta; clockPrevious = bodyTime;
            clockRealElapsed = now - clockRealStart;
            maxClockError = Math.Max(maxClockError, Math.Abs(clockElapsed - clockRealElapsed));
        }
        foreach (var bone in observed)
        {
            if (finalPrevious.TryGetValue(bone, out var old)) finalTravel[bone] += Quaternion.Angle(old, bone.localRotation);
            finalPrevious[bone] = bone.localRotation;
            maxRestSwing[bone] = Mathf.Max(maxRestSwing[bone], Quaternion.Angle(restRotations[bone], bone.localRotation));
            if (managed.Contains(bone) && lastPostFrame == Time.frameCount && post.TryGetValue(bone, out var solved))
                maxFinalOverwrite = Mathf.Max(maxFinalOverwrite, Quaternion.Angle(solved, bone.localRotation));
        }
        finalFrames++;
        if (finalFrames == 175) CheckSkinning();
    }
    void CheckSkinning()
    {
        var bake = typeof(RecoveredPrismRendererFeature).GetNestedType("DrawAnim2D3DForwardPass", System.Reflection.BindingFlags.NonPublic)
            .GetMethod("GetOrBakeMesh", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var skins = model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.name == "backHair" || r.name == "ear" || r.bones.Any(t => t != null && t.name.StartsWith("Skirt_"))).ToArray();
        var poses = observed.ToDictionary(t => t, t => t.localRotation);
        var meshes = new Dictionary<SkinnedMeshRenderer, Vector3[]>();
        var scratch = new Mesh();
        float cacheError = 0, deformation = 0;
        try
        {
            foreach (var skin in skins)
            {
                skin.BakeMesh(scratch, true);
                var actual = scratch.vertices; meshes[skin] = actual;
                var cached = ((Mesh)bake.Invoke(null, new object[] { skin })).vertices;
                for (var i = 0; i < actual.Length; i++) cacheError = Mathf.Max(cacheError, (actual[i] - cached[i]).magnitude);
            }
            foreach (var pair in restRotations) pair.Key.localRotation = pair.Value;
            foreach (var skin in skins)
            {
                skin.BakeMesh(scratch, true);
                var rest = scratch.vertices; var actual = meshes[skin]; float partDeformation = 0;
                for (var i = 0; i < actual.Length; i++) partDeformation = Mathf.Max(partDeformation, skin.transform.TransformVector(actual[i] - rest[i]).magnitude);
                deformation = Mathf.Max(deformation, partDeformation);
                Debug.Log($"[SecondaryBinding] skin={skin.name} physicsVertexDisplacement={partDeformation:F6}");
            }
        }
        finally
        {
            foreach (var pair in poses) pair.Key.localRotation = pair.Value;
            UnityEngine.Object.Destroy(scratch);
        }
        skinningChecked = skins.Length >= 3 && cacheError < .00001f && deformation > .001f;
        Debug.Log($"[SecondaryBinding] skinning skins={skins.Length} cacheError={cacheError:F7} physicalDeformation={deformation:F6} passed={skinningChecked}");
    }
    IEnumerator Start()
    {
        var db = CharacterDatabase.Instance; var loader = CharacterLoader.Instance;
        var deadline = Time.realtimeSinceStartupAsDouble + 130;
        while (!db.IsLoaded)
        { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
        loader.SuspendSpringPhysicsRefresh();
        var bundles = new[] { "D5ERAM2GF7OXPBWM2MMDXYPGVE", "O2JWFNARYNKO77PWJ7DCZIM7HQ", "LHK2RHCZ5ME5C4GLEKIUO2TNAE", "QDGULNRTBBEBYPL2JMMLW2JZPM", "3NDKGCQMXVB7IX3SXDH5YYXZIU" };
        foreach (var bundle in bundles)
        {
            var entry = db.AllEntries.Single(e => e.BundleName == bundle);
            yield return loader.PrefetchPartAsync(entry);
            if (bundle == bundles[0]) loader.LoadBody(entry);
            else if (bundle == bundles[1]) loader.LoadHead(entry);
            else if (bundle == bundles[2]) loader.LoadHair(entry);
            else loader.LoadAccessory(bundle, entry);
            yield return null;
        }
        loader.ResumeSpringPhysicsRefresh();
        do
        { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
        while (loader.IsSpringPhysicsRefreshPending || loader.CurrentModel.GetComponent<MagicaActivationRunner>() is { IsRunning: true });
        model = loader.CurrentModel;
        PrismGamePhysicsParameterRegression.ValidateModel(model);
        if(Environment.GetCommandLineArgs().Contains("-prismCheckSpringCache"))
            PrismSpringCacheRegression.Validate(model.GetComponent<SimpleSpringBonePhysics>());
        var animator = model.GetComponent<Animator>();
        head = animator.GetBoneTransform(HumanBodyBones.Head);
        managed = MagicaClothRuntimeActivator.CollectManagedBones(model);
        var renderers = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (var smr in renderers.Where(r => Path(r.transform).Contains("/Hair/") || Path(r.transform).Contains("Accessory_")))
        {
            var weighted = new HashSet<int>();
            foreach (var w in smr.sharedMesh.boneWeights)
            { if (w.weight0 > 0) weighted.Add(w.boneIndex0); if (w.weight1 > 0) weighted.Add(w.boneIndex1); if (w.weight2 > 0) weighted.Add(w.boneIndex2); if (w.weight3 > 0) weighted.Add(w.boneIndex3); }
            var bones = smr.bones;
            Debug.Log($"[SecondaryBinding] renderer={Path(smr.transform)} managed={weighted.Count(i => i < bones.Length && managed.Contains(bones[i]))}/{weighted.Count} weightedBones={string.Join("|", weighted.Select(i => i < bones.Length ? Path(bones[i]) : "<invalid>"))}");
        }
        foreach (var t in renderers.Where(r => Path(r.transform).Contains("Accessory_")).SelectMany(r => r.bones).Where(t => t != null && t.name.Equals("acce", StringComparison.OrdinalIgnoreCase)).Distinct())
        { accessoryRest[t] = head.InverseTransformPoint(t.position); Debug.Log($"[SecondaryBinding] accessoryAnchor={Path(t)} followsHead={t.IsChildOf(head)}"); }
        observed = renderers.SelectMany(r => r.bones).Where(t => t != null && (t.name.StartsWith("HAIR_") || t.name.StartsWith("Skirt_") || t.name.StartsWith("acce_"))).Distinct().ToArray();
        foreach (var t in observed) { travel[t] = 0; postTravel[t] = 0; overwritten[t] = 0; finalTravel[t] = 0; maxRestSwing[t] = 0; restRotations[t] = t.localRotation; }
        MagicaCloth2.MagicaManager.OnPostSimulation += SamplePost;
        MagicaCloth2.MagicaManager.lastAfterLateUpdateDelegate += SampleFinal;
        if (Environment.GetCommandLineArgs().Contains("-prismSecondaryBeforeLate"))
            MagicaCloth2.MagicaManager.SetUpdateLocation(MagicaCloth2.TimeManager.UpdateLocation.BeforeLateUpdate);
        AnimationPlayer.Instance.PlayAsync("T5BFAV3CJDVTX5HDEFWG2YJKXA", "chara_initial_run05_lp", true);
        while (AnimationPlayer.Instance.CurrentClip == null)
        { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
        sampling = true;
        for (var i = 0; i < 180; i++) yield return null;
        sampling = false;
        foreach (var t in observed)
            Debug.Log($"[SecondaryBinding] bone={Path(t)} managed={managed.Contains(t)} lateTravel={travel[t]:F3} postTravel={postTravel[t]:F3} finalTravel={finalTravel[t]:F3} maxRestSwing={maxRestSwing[t]:F3}");
        var spring = model.GetComponent<SimpleSpringBonePhysics>();
        Debug.Log($"[SecondaryBinding] clock animation={clockElapsed:F6} realtime={clockRealElapsed:F6} maxError={maxClockError:F6}");
        Debug.Log($"[SecondaryBinding] COMPLETE frames={frames} postFrames={postFrames} finalFrames={finalFrames} springEnabled={spring.enabled} suspended={spring.PartLoadingSuspended} maxAccessoryDrift={maxAccessoryDrift:F6} maxFinalOverwrite={maxFinalOverwrite:F5} hairFinalTravel={observed.Where(t => managed.Contains(t) && t.name.StartsWith("HAIR_")).Sum(t => finalTravel[t]):F3} skirtFinalTravel={observed.Where(t => t.name.StartsWith("Skirt_")).Sum(t => finalTravel[t]):F3} mode={MagicaCloth2.MagicaManager.GetUpdateLocation()}");
        if (Environment.GetCommandLineArgs().Contains("-prismExpectSecondaryFixed") &&
            (!skinningChecked || (Environment.GetCommandLineArgs().Contains("-prismCheckRealtimeClock") && maxClockError > .05) || accessoryRest.Count == 0 || maxAccessoryDrift > .0001f || accessoryRest.Keys.Any(t => !t.IsChildOf(head)) || maxFinalOverwrite > .1f || finalFrames < 170 ||
             observed.Any(t => t.name.StartsWith("acce_Earbob_") && !t.name.EndsWith("end") && !managed.Contains(t)) ||
             observed.Where(t => managed.Contains(t) && t.name.StartsWith("HAIR_")).Sum(t => finalTravel[t]) < 1f || observed.Where(t => t.name.StartsWith("Skirt_")).Sum(t => finalTravel[t]) < 1f))
        { Debug.LogError("[SecondaryBinding] FAIL"); EditorApplication.Exit(1); yield break; }
        if (Environment.GetCommandLineArgs().Contains("-prismSecondaryTransitions"))
        {
            var root = accessoryRest.Keys.Single();
            var canonicalPosition = root.localPosition; var canonicalRotation = root.localRotation;
            foreach (var bundle in new[] { "33TZR5EXE7ULKMYY4GCTHFZEEE", bundles[0] })
            {
                var entry = db.AllEntries.Single(e => e.BundleName == bundle);
                yield return loader.PrefetchPartAsync(entry);
                // Preserve accessories while replacing a body in an animated pose.
                loader.LoadBody(entry);
                do { yield return null; }
                while (loader.IsSpringPhysicsRefreshPending || model.GetComponent<MagicaActivationRunner>() is { IsRunning: true });
                head = model.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
                var error = Vector3.Distance(root.localPosition, canonicalPosition);
                var angle = Quaternion.Angle(root.localRotation, canonicalRotation);
                if (!root.IsChildOf(head) || error > .0001f || angle > .1f || AnimationPlayer.Instance.IsPreviewActive)
                { Debug.LogError($"[SecondaryBinding] FAIL body swap anchor: {error}/{angle}"); EditorApplication.Exit(1); yield break; }
                AnimationPlayer.Instance.Play("T5BFAV3CJDVTX5HDEFWG2YJKXA", "chara_initial_run05_lp", true);
                for (var i = 0; i < 25; i++) yield return null;
                // Replace an ear part without stopping the body action.
                var earEntry = db.AllEntries.Single(e => e.BundleName == bundles[3]);
                loader.LoadAccessory(bundles[3], earEntry);
                do { yield return null; }
                while (loader.IsSpringPhysicsRefreshPending || model.GetComponent<MagicaActivationRunner>() is { IsRunning: true });
                root = model.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                    .Where(r => Path(r.transform).Contains(bundles[3])).SelectMany(r => r.bones).First(t => t != null && t.name == "acce");
                error = Vector3.Distance(root.localPosition, canonicalPosition); angle = Quaternion.Angle(root.localRotation, canonicalRotation);
                var owned = MagicaClothRuntimeActivator.CollectManagedBones(model);
                var earBones = root.GetComponentsInChildren<Transform>(true).Where(t => t.name.StartsWith("acce_Earbob_") && !t.name.EndsWith("end")).ToArray();
                Debug.Log($"[SecondaryBinding] transition body={bundle} distance={error:F6} angle={angle:F4} followsHead={root.IsChildOf(head)} ownedEarBones={earBones.Count(owned.Contains)}/{earBones.Length} bodyPlaying={AnimationPlayer.Instance.IsPreviewActive}");
                if (!root.IsChildOf(head) || error > .0001f || angle > .1f || earBones.Any(t => !owned.Contains(t)) || !AnimationPlayer.Instance.IsPreviewActive)
                { Debug.LogError("[SecondaryBinding] FAIL animated accessory reload"); EditorApplication.Exit(1); yield break; }
                for (var i = 0; i < 25; i++) yield return null;
            }
            Debug.Log("[SecondaryBinding] TRANSITIONS COMPLETE bodySwap=2 animatedEarReload=2 noDesktopControl=True");
        }
        EditorApplication.Exit(0);
    }
}
