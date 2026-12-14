using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class PrismFacePlaybackRegression
{
    const string Pending = "Prism.FacePlaybackRegression.Pending";
    static PrismFacePlaybackRegression() => EditorApplication.playModeStateChanged += OnMode;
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
        Application.targetFrameRate = 60; QualitySettings.vSyncCount = 0;
        Time.captureDeltaTime = 1f / 60f;
        var host = new GameObject("__FacePlaybackRegression");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>();
        host.AddComponent<CharacterLoader>(); host.AddComponent<AnimationPlayer>();
        host.AddComponent<PrismFacePlaybackObservation>();
    }
}

[DefaultExecutionOrder(20000)]
public sealed class PrismFacePlaybackObservation : MonoBehaviour
{
    static readonly BindingFlags PrivateStatic = BindingFlags.NonPublic | BindingFlags.Static;
    MethodInfo getBake;
    SkinnedMeshRenderer[] renderers;
    Transform bodyHead, faceHead, faceGroup, rig;
    Vector3 initialFaceLocal, initialFaceBody, initialGroup;
    Mesh reference;
    bool physics;
    bool sampling;
    int frames, staleFrames, faceStaleFrames;
    float maxMeshError, maxFaceError, maxFaceLocal, maxFaceBody, maxGroupDelta;
    double bakeMs;
    int simulationFrames;
    void OnDestroy() => MagicaCloth2.MagicaManager.OnPostSimulation -= SampleAfterPhysics;
    void SampleAfterPhysics() { if (sampling && physics) { simulationFrames++; Observe(); } }

    IEnumerator Start()
    {
        var db = CharacterDatabase.Instance; var loader = CharacterLoader.Instance;
        physics = Environment.GetCommandLineArgs().Contains("-prismFaceWithPhysics");
        MagicaClothRuntimeActivator.EnableGameActivation = physics;
        var deadline = Time.realtimeSinceStartupAsDouble + 100;
        while (!db.IsLoaded)
        { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
        loader.SuspendSpringPhysicsRefresh();
        foreach (var bundle in new[] { "2NIFPVV4SMAZQ2DHA6T2VVYHWQ", "O2JWFNARYNKO77PWJ7DCZIM7HQ", "3L254VPST26ASE5HYPTPM3HESA" })
        {
            var e = db.AllEntries.Single(x => x.BundleName == bundle);
            yield return loader.PrefetchPartAsync(e);
            if (bundle == "2NIFPVV4SMAZQ2DHA6T2VVYHWQ") loader.LoadBody(e);
            else if (bundle == "O2JWFNARYNKO77PWJ7DCZIM7HQ") loader.LoadHead(e);
            else loader.LoadHair(e);
            yield return null;
        }
        if (physics)
        {
            loader.ResumeSpringPhysicsRefresh();
            while (loader.IsSpringPhysicsRefreshPending || loader.CurrentModel.GetComponent<MagicaActivationRunner>() is { IsRunning: true })
            { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
            MagicaCloth2.MagicaManager.OnPostSimulation += SampleAfterPhysics;
        }
        var player = AnimationPlayer.Instance;
        if (Environment.GetCommandLineArgs().Contains("-prismProbeFaceRebind"))
        {
            yield return PrismFaceRebindRegression.RunLoaded();
            yield break;
        }
        var profile = Environment.GetCommandLineArgs().Contains("-prismProbeProfileBlack");
        if (profile) player.Play("TGWA44NHXVZAWKUXXWQ5BTXZRU", "006_MultiS", true);
        else player.Play("5YB3JKGZD6YTDHELVWOGMJ3NXM", "900_DressO_03_Cute_01_pose.anim", true);
        var model = loader.CurrentModel;
        if (player.CurrentClip == null || !player.BeginExternalBakeCapture(model))
        { Debug.LogError("[FacePlaybackRegression] Cannot play source clip"); EditorApplication.Exit(1); yield break; }
        getBake = typeof(RecoveredPrismRendererFeature).GetNestedType("DrawAnim2D3DForwardPass", BindingFlags.NonPublic)
            .GetMethod("GetOrBakeMesh", PrivateStatic);
        renderers = model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh != null).ToArray();
        bodyHead = model.GetComponent<Animator>().GetBoneTransform(HumanBodyBones.Head);
        faceGroup = loader.CurrentHead.GetComponentsInChildren<Transform>(true).First(t => t.name == "face_boneGp");
        faceHead = faceGroup.GetComponentsInChildren<Transform>(true).First(t => t.name == "Head");
        rig = faceGroup.parent;
        reference = new Mesh();
        var companion = (AnimationClip)typeof(AnimationPlayer).GetField("_faceCompanionClip", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(player);
        if (companion != null)
        {
            var bindings = AnimationUtility.GetCurveBindings(companion);
            foreach (var b in bindings.Where(b => b.path == "" || b.path.EndsWith("/Head") || b.path == "face_boneGp"))
            {
                var c = AnimationUtility.GetEditorCurve(companion, b);
                Debug.Log($"[FacePlaybackRegression] binding={b.path}:{b.propertyName} keys={c.length} range={c.keys.Min(k => k.value):F6}..{c.keys.Max(k => k.value):F6}");
            }
        }
        if (profile)
        {
            gameObject.AddComponent<PrismProfileBlackObservation>().Configure(player, faceHead);
            yield break;
        }
        if (Environment.GetCommandLineArgs().Contains("-prismCaptureFaceGpu"))
        {
            gameObject.AddComponent<PrismFaceShadowGpuObservation>().Configure(player, renderers, faceHead, getBake);
            yield break;
        }
        for (var i = 0; i < 120; i++)
        {
            player.EvaluateExternalBakeSample(i / 60f);
            sampling = true;
            yield return null;
        }
        sampling = false;
        Debug.Log($"[FacePlaybackRegression] frames={frames} renderers={renderers.Length} staleFrames={staleFrames} faceStaleFrames={faceStaleFrames} maxMeshError={maxMeshError:F6} maxFaceError={maxFaceError:F6} maxFaceLocalShift={maxFaceLocal:F6} maxFaceBodyShift={maxFaceBody:F6} maxGroupDelta={maxGroupDelta:F6} bakeMsPerFrame={bakeMs / Math.Max(frames,1):F3} physics={physics} simulationFrames={simulationFrames}");
        var enforce = Environment.GetCommandLineArgs().Contains("-prismExpectFacePlaybackFixed");
        if (enforce && (frames < 100 || (physics && simulationFrames < 100) || staleFrames != 0 || faceStaleFrames != 0 || maxMeshError > .00001f || maxFaceBody > .0001f))
        { Debug.LogError("[FacePlaybackRegression] FAIL stale draw mesh or detached face"); EditorApplication.Exit(1); yield break; }
        Debug.Log("[FacePlaybackRegression] COMPLETE noGraphics=True noDesktopControl=True");
        EditorApplication.Exit(0);
    }

    void LateUpdate()
    {
        if (!physics) Observe();
    }
    void Observe()
    {
        if (!sampling) return;
        try
        {
            var faceBody = bodyHead.InverseTransformPoint(faceHead.position);
            if (frames == 0) { initialFaceLocal = faceHead.localPosition; initialFaceBody = faceBody; initialGroup = faceGroup.localPosition; }
            maxFaceLocal = Mathf.Max(maxFaceLocal, Vector3.Distance(faceHead.localPosition, initialFaceLocal));
            maxFaceBody = Mathf.Max(maxFaceBody, Vector3.Distance(faceBody, initialFaceBody));
            maxGroupDelta = Mathf.Max(maxGroupDelta, Vector3.Distance(faceGroup.localPosition, initialGroup));
            bool stale = false, faceStale = false;
            foreach (var r in renderers)
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var baked = (Mesh)getBake.Invoke(null, new object[] { r });
                bakeMs += timer.Elapsed.TotalMilliseconds;
                if (baked != getBake.Invoke(null, new object[] { r })) throw new Exception("Shadow/color mesh cache not shared");
                r.BakeMesh(reference, true);
                var a = reference.vertices; var b = baked.vertices;
                float delta = 0;
                for (var j = 0; j < a.Length; j += Math.Max(1, a.Length / 256))
                    delta = Mathf.Max(delta, Vector3.Distance(r.transform.TransformPoint(a[j]), r.transform.TransformPoint(b[j])));
                maxMeshError = Mathf.Max(maxMeshError, delta);
                if (delta > .00001f) stale = true;
                if (r.name.Contains("face_close")) { maxFaceError = Mathf.Max(maxFaceError, delta); if (delta > .00001f) faceStale = true; }
            }
            if (stale) staleFrames++;
            if (faceStale) faceStaleFrames++;
            frames++;
        }
        catch (Exception ex) { sampling = false; Debug.LogException(ex); EditorApplication.Exit(1); }
    }
}

// Optional off-screen GPU control experiment. No Game view, desktop capture,
// input automation or Player is opened. Only a 512px camera RenderTexture.
[DefaultExecutionOrder(25000)]
public sealed class PrismFaceShadowGpuObservation : MonoBehaviour
{
    AnimationPlayer player;
    SkinnedMeshRenderer[] skins;
    Transform head;
    MethodInfo getBake, faceCompanion;
    System.Collections.Generic.Dictionary<int, int> stamps;
    Camera camera;
    RenderTexture target;
    int phase;
    public void Configure(AnimationPlayer p, SkinnedMeshRenderer[] renderers, Transform bodyHead, MethodInfo bake)
    {
        player = p; skins = renderers; head = bodyHead; getBake = bake;
        if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            throw new Exception("GPU capture requires graphics (not -nographics)");
        faceCompanion = typeof(AnimationPlayer).GetMethod("ApplyFaceCompanion", BindingFlags.Instance | BindingFlags.NonPublic);
        stamps = (System.Collections.Generic.Dictionary<int, int>)getBake.DeclaringType.GetField("BakeFrameBySmr", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
        var go = new GameObject("OffscreenFaceCamera"); go.tag = "MainCamera";
        camera = go.AddComponent<Camera>(); camera.fieldOfView = 20; camera.nearClipPlane = .05f; camera.farClipPlane = 20;
        camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = new Color(.15f,.15f,.15f);
        camera.allowHDR = false;
        // The off-screen target is vertically inverted relative to the Player
        // backbuffer; compensate in this diagnostic camera, not production.
        target = new RenderTexture(512,512,24,RenderTextureFormat.ARGB32); target.Create(); camera.targetTexture = target;
        var light = new GameObject("OffscreenControlLight").AddComponent<Light>();
        light.type = LightType.Directional; light.intensity = 1; light.color = Color.white;
        light.transform.rotation = Quaternion.Euler(45,-30,0);
        UnityEngine.Rendering.RenderPipelineManager.endCameraRendering += Capture;
    }
    void Pose(float time)
    {
        player.EvaluateExternalBakeSample(time);
        faceCompanion.Invoke(player, new object[] { (double)time });
    }
    void LateUpdate()
    {
        if (camera == null) return;
        if (phase == 0)
        {
            Pose(.9f); stamps.Clear();
            foreach (var skin in skins) getBake.Invoke(null, new object[] { skin });
            Pose(1.1f);
            foreach (var skin in skins)
            {
                var name = skin.name.ToLowerInvariant();
                if (name.Contains("face_close") || name.Contains("eye_hole") || name.Contains("eyesclera") || name.Contains("eyelash") || name.Contains("eyebrow") || name.Contains("faceline"))
                    stamps.Remove(skin.GetInstanceID());
            }
        }
        else { Pose(1.1f); stamps.Clear(); }
        PrismCharSelfShadow.Enabled = phase != 2;
        var focus = head.position + head.up * .08f;
        camera.transform.position = focus + head.forward * 1.25f;
        camera.transform.LookAt(focus,head.up);
    }
    void Capture(UnityEngine.Rendering.ScriptableRenderContext context, Camera cam)
    {
        if (cam != camera) return;
        var previous = RenderTexture.active;
        var tex = new Texture2D(512,512,TextureFormat.RGBA32,false);
        try
        {
            RenderTexture.active = target; tex.ReadPixels(new Rect(0,0,512,512),0,0); tex.Apply();
            // File orientation only; flipping projection would cull front cards.
            var pixels = tex.GetPixels32();
            for (var y = 0; y < 256; y++) for (var x = 0; x < 512; x++)
            { var a=y*512+x; var b=(511-y)*512+x; var p=pixels[a]; pixels[a]=pixels[b]; pixels[b]=p; }
            tex.SetPixels32(pixels); tex.Apply();
            var folder = @"C:\Users\Akuuus\Desktop\PrismViewer_logs\FacePlayback20261119";
            System.IO.Directory.CreateDirectory(folder);
            var name = phase == 0 ? "stale-control" : phase == 1 ? "synchronized" : "synchronized-no-shadow-control";
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder,name + ".png"), tex.EncodeToPNG());
            Debug.Log($"[FaceShadowGpu] phase={phase} output={name} device={SystemInfo.graphicsDeviceType} currentShadow={PrismCharSelfShadow.MapValidThisFrame}");
        }
        finally { RenderTexture.active = previous; DestroyImmediate(tex); }
        if (++phase < 3) return;
        UnityEngine.Rendering.RenderPipelineManager.endCameraRendering -= Capture;
        Debug.Log("[FaceShadowGpu] COMPLETE offscreen=True noDesktopControl=True");
        EditorApplication.Exit(0);
    }
}
