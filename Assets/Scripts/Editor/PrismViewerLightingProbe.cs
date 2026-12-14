using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

// Offscreen diagnostics only. Calls the actual light-page handler and captures
// the production end-camera native shader draw, without desktop input.
[InitializeOnLoad]
public static class PrismViewerLightingProbe
{
    const string Pending = "Prism.ViewerLightingProbe";
    static PrismViewerLightingProbe() => EditorApplication.playModeStateChanged += OnMode;
    public static void Run()
    {
        PrismHoverTooltipRegression.Validate();
        SessionState.SetBool(Pending, true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    static void OnMode(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Pending, false)) return;
        SessionState.SetBool(Pending, false);
        Application.runInBackground = true; Application.targetFrameRate = 30; QualitySettings.vSyncCount = 0;
        var host = new GameObject("__LightingProbe");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>(); host.AddComponent<CharacterLoader>();
        host.AddComponent<AnimationPlayer>(); host.AddComponent<ViewerUI>(); host.AddComponent<PrismViewerLightingObservation>();
    }
}

[DefaultExecutionOrder(31000)]
public sealed class PrismViewerLightingObservation : MonoBehaviour
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    Camera probeCamera; RenderTexture target; Texture2D readback;
    Color32[] captured; bool capture;
    Transform[] frozenTransforms; Vector3[] frozenPositions, frozenScales; Quaternion[] frozenRotations;
    readonly Dictionary<string, Color32[]> images = new();
    readonly Dictionary<string, Vector4> ambient = new();
    readonly Dictionary<string, Vector4> directions = new();
    IEnumerator Start()
    {
        var ui = GetComponent<ViewerUI>(); var loader = CharacterLoader.Instance;
        var cameraObject = new GameObject("OffscreenLightingCamera"); cameraObject.tag = "MainCamera";
        probeCamera = cameraObject.AddComponent<Camera>(); probeCamera.clearFlags = CameraClearFlags.SolidColor;
        probeCamera.backgroundColor = new Color(.1f, .1f, .1f);
        probeCamera.transform.position = new Vector3(0, 1.1f, -3);
        probeCamera.transform.LookAt(new Vector3(0, .8f, 0));
        probeCamera.fieldOfView = 35; probeCamera.nearClipPlane = .05f; probeCamera.farClipPlane = 30;
        target = new RenderTexture(512, 640, 24, RenderTextureFormat.ARGB32); target.Create(); probeCamera.targetTexture = target;
        readback = new Texture2D(512, 640, TextureFormat.RGBA32, false);
        var deadline = Time.realtimeSinceStartupAsDouble + 150;
        while (!(bool)typeof(ViewerUI).GetField("_dbReady", Private).GetValue(ui))
        { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
        Set(ui, "_selectedChar", "20"); MagicaClothRuntimeActivator.CurrentCharacterId = "20";
        typeof(ViewerUI).GetMethod("RefreshParts", Private).Invoke(ui, null);
        do { yield return null; if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } }
        while ((bool)typeof(ViewerUI).GetProperty("IsCharacterLoadPending", Private).GetValue(ui) || loader.IsSpringPhysicsRefreshPending || loader.CurrentModel.GetComponent<MagicaActivationRunner>() is { IsRunning: true });
        AnimationPlayer.Instance.Stop();
        for (var i = 0; i < 20; i++) yield return null;
        foreach (var behaviour in loader.CurrentModel.GetComponentsInChildren<Behaviour>(true)) behaviour.enabled = false;
        ui.enabled = false;
        for (var i = 0; i < 10; i++) yield return null;
        frozenTransforms = loader.CurrentModel.GetComponentsInChildren<Transform>(true);
        frozenPositions = new Vector3[frozenTransforms.Length]; frozenScales = new Vector3[frozenTransforms.Length];
        frozenRotations = new Quaternion[frozenTransforms.Length];
        for (var i = 0; i < frozenTransforms.Length; i++)
        { frozenPositions[i] = frozenTransforms[i].localPosition; frozenRotations[i] = frozenTransforms[i].localRotation; frozenScales[i] = frozenTransforms[i].localScale; }
        var output = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PrismViewer_logs", "LightingInputs20261120");
        Directory.CreateDirectory(output);
        foreach (var renderer in loader.CurrentModel.GetComponentsInChildren<Renderer>(true))
            foreach (var m in renderer.sharedMaterials)
                if (m != null) Debug.Log($"[LightingProbe] material={m.name} shader={m.shader.name} influence={(m.HasProperty("_LightInfluence") ? m.GetFloat("_LightInfluence") : -1)} shade={(m.HasProperty("_ShadeOn") ? m.GetFloat("_ShadeOn") : -1)}");
        var baseView = PrismCharSelfShadow.LightView(probeCamera);
        RenderPipelineManager.endCameraRendering += EndCamera;
        RenderPipelineManager.beginCameraRendering += BeginCamera;
        foreach (var item in new[] {
            ("default", 1.45f, .92f, -30f, 50f), ("ambient-zero", 1.45f, 0f, -30f, 50f),
            ("ambient-high", 1.45f, 1.5f, -30f, 50f), ("key-zero-ambient-zero", 0f, 0f, -30f, 50f),
            ("key-zero-ambient-one", 0f, 1f, -30f, 50f), ("yaw-left", 1.45f, .92f, -100f, 20f),
            ("yaw-right", 1.45f, .92f, 100f, 20f), ("default-repeat", 1.45f, .92f, -30f, 50f) })
        {
            Set(ui, "_lightIntensity", item.Item2); Set(ui, "_ambientIntensity", item.Item3);
            Set(ui, "_lightYaw", item.Item4); Set(ui, "_lightPitch", item.Item5);
            typeof(ViewerUI).GetMethod("ApplyPreviewLight", Private).Invoke(ui, null);
            for (var i = 0; i < 3; i++) yield return null;
            captured = null; capture = true;
            while (captured == null) { if (Time.realtimeSinceStartupAsDouble > deadline) { EditorApplication.Exit(1); yield break; } yield return null; }
            images[item.Item1] = captured;
            ambient[item.Item1] = Shader.GetGlobalVector("_SaturateLightColorAmbientSky");
            directions[item.Item1] = RecoveredPrismShaderGlobals.MainLightPosition;
            File.WriteAllBytes(Path.Combine(output, item.Item1 + ".png"), readback.EncodeToPNG());
            Debug.Log($"[LightingProbe] case={item.Item1} mainColor={RecoveredPrismShaderGlobals.MainLightColor:F4} direction={directions[item.Item1]:F4} ambientSky={RenderSettings.ambientSkyColor:F4} summedAmbient={ambient[item.Item1]:F4} selfShadowViewDelta={MatrixDelta(baseView, PrismCharSelfShadow.LightView(probeCamera)):F8}");
        }
        var passed = true;
        foreach (var key in images.Keys) Debug.Log($"[LightingProbe] vsDefault={key} {Difference(images["default"], images[key])}");
        if ((ambient["ambient-zero"] - ambient["ambient-high"]).sqrMagnitude > 1e-8f) passed = false;
        if ((ambient["key-zero-ambient-zero"] - ambient["key-zero-ambient-one"]).sqrMagnitude < .01f) passed = false;
        if ((directions["yaw-left"] - directions["yaw-right"]).sqrMagnitude < .1f) passed = false;
        if (ChangedPixels(images["default"], images["default-repeat"]) > 100) passed = false;
        if (ChangedPixels(images["default-repeat"], images["yaw-left"]) < 100) passed = false;
        Debug.Log($"[LightingProbe] {(passed ? "PASS" : "FAIL")} productionUiHandler=True realNativeDraw=True noDesktopInput=True output={output}");
        EditorApplication.Exit(passed ? 0 : 1);
    }
    static void Set(ViewerUI ui, string field, object value) => typeof(ViewerUI).GetField(field, Private).SetValue(ui, value);
    static float MatrixDelta(Matrix4x4 a, Matrix4x4 b) { var delta = 0f; for (var i = 0; i < 16; i++) delta = Mathf.Max(delta, Mathf.Abs(a[i] - b[i])); return delta; }
    static string Difference(Color32[] a, Color32[] b)
    {
        var changed = 0; double sum = 0;
        for (var i = 0; i < a.Length; i++)
        {
            var error = Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) + Math.Abs(a[i].b - b[i].b);
            if (error > 8) changed++; sum += error;
        }
        return $"changedPixels={changed} meanRgbAbs={sum / (a.Length * 3 * 255):F6}";
    }
    static int ChangedPixels(Color32[] a, Color32[] b)
    {
        var count = 0;
        for (var i = 0; i < a.Length; i++)
            if (Math.Abs(a[i].r - b[i].r) + Math.Abs(a[i].g - b[i].g) + Math.Abs(a[i].b - b[i].b) > 8) count++;
        return count;
    }
    void LateUpdate() => FreezeGeometry();
    void BeginCamera(ScriptableRenderContext context, Camera camera) => FreezeGeometry();
    void FreezeGeometry()
    {
        if (frozenTransforms == null) return;
        for (var i = 0; i < frozenTransforms.Length; i++)
        {
            frozenTransforms[i].SetLocalPositionAndRotation(frozenPositions[i], frozenRotations[i]);
            frozenTransforms[i].localScale = frozenScales[i];
        }
    }
    void EndCamera(ScriptableRenderContext context, Camera camera)
    {
        if (!capture || camera != probeCamera) return;
        capture = false;
        var previous = RenderTexture.active; RenderTexture.active = target;
        readback.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0); readback.Apply();
        captured = readback.GetPixels32(); RenderTexture.active = previous;
    }
    void OnDestroy()
    {
        RenderPipelineManager.endCameraRendering -= EndCamera;
        RenderPipelineManager.beginCameraRendering -= BeginCamera;
    }
}
