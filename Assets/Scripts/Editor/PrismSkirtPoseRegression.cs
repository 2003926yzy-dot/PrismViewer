using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class PrismSkirtPoseRegression
{
    const string Pending = "Prism.SkirtPoseRegression.Pending";
    static PrismSkirtPoseRegression() => EditorApplication.playModeStateChanged += OnMode;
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
        Time.captureDeltaTime = 1f / 60f;
        var host = new GameObject("__SkirtPoseRegression");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>(); host.AddComponent<CharacterLoader>();
        host.AddComponent<AnimationPlayer>();
        host.AddComponent<PrismSkirtPoseObservation>();
    }
}

public sealed class PrismSkirtPoseObservation : MonoBehaviour
{
    [Serializable] public sealed class Node { public string name, parent, path; public Vector3 world, local; public Quaternion rotation; }
    [Serializable] public sealed class Surface { public string name; public Vector3[] vertices; public int[] triangles; }
    [Serializable] public sealed class Frame { public Node[] nodes; public Surface[] surfaces; }
    static readonly string Output = @"C:\Users\Akuuus\Desktop\PrismViewer_logs\SkirtPose20261119";
    readonly Dictionary<Transform, (Vector3 p, Quaternion q, Vector3 s)> rest = new();
    static FieldInfo Field(string name) => typeof(SimpleSpringBonePhysics).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

    IEnumerator Start()
    {
        var db = CharacterDatabase.Instance; var loader = CharacterLoader.Instance;
        var deadline = Time.realtimeSinceStartupAsDouble + 120;
        while (!db.IsLoaded) { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
        loader.SuspendSpringPhysicsRefresh();
        foreach (var bundle in new[] { "4NT5FDSOIWXMTZG3DRMOZQW24E", "O2JWFNARYNKO77PWJ7DCZIM7HQ", "PKKVKVPDNDAG6DP5NGVJLMMX3E", "7AX5ZGVAGZBZHGP6UGWSLM3IBU", "LCBXZKCZCAWWIBLNNC5WWIDNQY" })
        {
            var entry = db.AllEntries.Single(e => e.BundleName == bundle);
            yield return loader.PrefetchPartAsync(entry);
            if (bundle == "4NT5FDSOIWXMTZG3DRMOZQW24E") loader.LoadBody(entry);
            else if (bundle == "O2JWFNARYNKO77PWJ7DCZIM7HQ") loader.LoadHead(entry);
            else if (bundle == "PKKVKVPDNDAG6DP5NGVJLMMX3E") loader.LoadHair(entry);
            else loader.LoadAccessory(bundle, entry);
            yield return null;
        }
        var model = loader.CurrentModel;
        var authoredOwners = model.GetComponentsInChildren<PRISM.SwayString>(true);
        Debug.Log($"[SkirtPose] authoredOwners={authoredOwners.Length} roots={authoredOwners.Count(o => o.rootBone != null)}");
        foreach (var owner in authoredOwners.Where(o => o.rootBone != null && o.rootBone.name.StartsWith("Skirt_")).Take(3))
            Debug.Log($"[SkirtPose] authored owner={owner.name} root={owner.rootBone.name} type={owner.swayType} angle={owner.angleCap} thigh={owner.thighCollide} skirt={owner.skirtCollide} spine={owner.spineCollide}");
        foreach (var t in model.GetComponentsInChildren<Transform>(true)) rest[t] = (t.localPosition, t.localRotation, t.localScale);
        Directory.CreateDirectory(Output);
        Dump(model, "authored");
        loader.ResumeSpringPhysicsRefresh();
        do
        {
            if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; }
            yield return null;
        } while (loader.IsSpringPhysicsRefreshPending || model.GetComponent<MagicaActivationRunner>() is { IsRunning: true });
        var spring = model.GetComponent<SimpleSpringBonePhysics>(); spring.enabled = false;
        foreach (var original in authoredOwners)
        {
            if (model.GetComponentsInChildren<PRISM.SwayString>(true).Count(o => o.rootBone == original.rootBone) != 1)
            { Debug.LogError("[SkirtPose] Duplicate physical owner: " + original.rootBone.name); EditorApplication.Exit(1); yield break; }
        }
        Debug.Log("[SkirtPose] " + string.Join("\n", spring.DescribeCollisionProxies(100)));
        Debug.Log("[SkirtPose] " + string.Join("\n", spring.DescribeSwaySegmentTuning(100)));
        var proxies = (IList)Field("collisionProxies").GetValue(spring);
        var savedProxies = new object[proxies.Count]; proxies.CopyTo(savedProxies, 0);
        var originalGround = Field("hasRestoredGroundPlane").GetValue(spring);
        var owners = model.GetComponentsInChildren<PRISM.SwayString>(true);
        var onStates = new Dictionary<global::SwayString.ColliderParam, bool>();
        foreach (var owner in owners)
            foreach (var param in (owner.calcedParam ?? Array.Empty<global::SwayString.ColliderParam>()).Concat(owner.colliderParam ?? Array.Empty<global::SwayString.ColliderParam>()))
                if (param != null) onStates[param] = param.on;
        foreach (var owner in owners.Where(o => o.rootBone != null && o.rootBone.name.StartsWith("Skirt_")).Take(3))
            Debug.Log($"[SkirtPose] owner={owner.rootBone.name} collideIdx={owner.RestoredColliderIndex} offsets={string.Join(",", owner.RestoredCollisionOffsets ?? Array.Empty<int>())} params={owner.calcedParam?.Length}");
        var variants = Environment.GetCommandLineArgs().Contains("-prismSkirtBaselineOnly") ? new[] { "baseline" } :
            new[] { "baseline", "noProxies", "noPoints", "noOwnerCollisions", "noContacts" };
        foreach (var variant in variants)
        {
            foreach (var pair in rest) if (pair.Key != null) { pair.Key.localPosition = pair.Value.p; pair.Key.localRotation = pair.Value.q; pair.Key.localScale = pair.Value.s; }
            proxies.Clear(); foreach (var proxy in savedProxies) proxies.Add(proxy);
            spring.useRestoredSwayPointConstraints = variant != "noPoints" && variant != "noContacts";
            Field("hasRestoredGroundPlane").SetValue(spring, variant == "noContacts" ? false : originalGround);
            if (variant == "noProxies" || variant == "noContacts") proxies.Clear();
            foreach (var pair in onStates) pair.Key.on = variant == "noContacts" || variant == "noOwnerCollisions" ? false : pair.Value;
            spring.ResetSimulation(true);
            Dump(model, variant + "_rest");
            for (var step = 0; step < 120; step++) spring.SimulateStep(1f / 60f);
            Dump(model, variant + "_120");
            var skirt = rest.Keys.Where(t => t != null && t.name.StartsWith("Skirt_"));
            var maxLocalChange = skirt.Max(t => Quaternion.Angle(rest[t].q, t.localRotation));
            Debug.Log($"[SkirtPose] variant={variant} maxLocalChange={maxLocalChange:F3} nodes={skirt.Count()}");
            // A quiet, unanimated skirt must not turn upwards. The original
            // reproducer failed by 123.64 degrees; movement alone is not a pass.
            if (variant == "baseline" && maxLocalChange > 10f)
            { Debug.LogError("[SkirtPose] Idle skirt shape regression."); EditorApplication.Exit(1); yield break; }
            yield return null;
        }
        foreach (var pair in rest) if (pair.Key != null) { pair.Key.localPosition = pair.Value.p; pair.Key.localRotation = pair.Value.q; pair.Key.localScale = pair.Value.s; }
        proxies.Clear(); foreach (var proxy in savedProxies) proxies.Add(proxy);
        foreach (var pair in onStates) pair.Key.on = pair.Value;
        Field("hasRestoredGroundPlane").SetValue(spring, originalGround);
        spring.useRestoredSwayPointConstraints = true;
        spring.ResetSimulation(true); spring.enabled = true;
        var managed = MagicaClothRuntimeActivator.CollectManagedBones(model);
        var movingSkirt = rest.Keys.Where(t => t != null && t.name.StartsWith("Skirt_") && !managed.Contains(t) && AnimationUtility.CalculateTransformPath(t, model.transform).StartsWith("Body/MODEL_00/")).ToArray();
        var movingHair = managed.Where(t => t != null && t.name.StartsWith("HAIR_")).ToArray();
        var previousSkirt = movingSkirt.Select(t => t.localRotation).ToArray();
        var previousHair = movingHair.Select(t => t.localRotation).ToArray();
        var player = AnimationPlayer.Instance;
        foreach (var cloth in model.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true))
            Debug.Log($"[SkirtPose] cloth={cloth.name} culling={cloth.SerializeData.cullingSettings.cameraCullingMode} invisible={cloth.Process.IsCameraCullingInvisible()} enabled={cloth.enabled}");
        player.PlayAsync("TMYZQI6TAPEPLMGFJESM3ASB3A", "chara_initial_run04_lp", true);
        while (player.CurrentClip == null)
        {
            if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; }
            yield return null;
        }
        float skirtTravel = 0, hairTravel = 0;
        var magicaFrames = 0;
        // Magica restores local rotations early in the frame. Observe the
        // completed simulation, not the coroutine's pre-physics Update phase.
        void SampleHair()
        {
            for (var i = 0; i < movingHair.Length; i++)
            {
                if (magicaFrames > 0) hairTravel += Quaternion.Angle(previousHair[i], movingHair[i].localRotation);
                previousHair[i] = movingHair[i].localRotation;
            }
            magicaFrames++;
        }
        MagicaCloth2.MagicaManager.OnPostSimulation += SampleHair;
        for (var step = 0; step < 120; step++)
        {
            yield return null;
            for (var i = 0; i < movingSkirt.Length; i++) { skirtTravel += Quaternion.Angle(previousSkirt[i], movingSkirt[i].localRotation); previousSkirt[i] = movingSkirt[i].localRotation; }
        }
        MagicaCloth2.MagicaManager.OnPostSimulation -= SampleHair;
        var animator = model.GetComponent<Animator>();
        var up = (animator.GetBoneTransform(HumanBodyBones.Head).position - animator.GetBoneTransform(HumanBodyBones.Hips).position).normalized;
        Debug.Log($"[SkirtPose] playback skirtBones={movingSkirt.Length} hairBones={movingHair.Length} magicaFrames={magicaFrames} skirtTravel={skirtTravel:F3} hairTravel={hairTravel:F3} bodyUpY={up.y:F4} avatar={animator.avatar.name}");
        if (movingSkirt.Length == 0 || movingHair.Length == 0 || magicaFrames < 100 || skirtTravel < .1f || hairTravel < .1f || up.y < .7f || animator.avatar.name != "New_animAvatar")
        { Debug.LogError("[SkirtPose] Playback physics regression."); EditorApplication.Exit(1); yield break; }
        Debug.Log("[SkirtPose] COMPLETE noPlayerLaunched=True noGraphics=True");
        EditorApplication.Exit(0);
    }

    static void Dump(GameObject root, string tag)
    {
        var nodes = root.GetComponentsInChildren<Transform>(true).Select(t => new Node { name = t.name, parent = t.parent?.name, path = AnimationUtility.CalculateTransformPath(t, root.transform), world = t.position, local = t.localPosition, rotation = t.localRotation }).ToArray();
        var surfaces = new List<Surface>();
        foreach (var renderer in root.transform.Find("Body").GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (renderer.sharedMesh == null || !renderer.enabled) continue;
            var mesh = new Mesh(); renderer.BakeMesh(mesh, false);
            surfaces.Add(new Surface { name = renderer.name, vertices = mesh.vertices.Select(p => renderer.transform.TransformPoint(p)).ToArray(), triangles = mesh.triangles });
            DestroyImmediate(mesh);
        }
        File.WriteAllText(Path.Combine(Output, tag + ".json"), JsonUtility.ToJson(new Frame { nodes = nodes, surfaces = surfaces.ToArray() }));
    }
}
