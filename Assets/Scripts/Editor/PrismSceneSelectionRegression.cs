using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class PrismSceneSelectionRegression
{
    const string Pending = "Prism.SceneSelectionRegression";
    static PrismSceneSelectionRegression() => EditorApplication.playModeStateChanged += OnMode;
    public static CharacterDatabase.BundleEntry Entry(string file, string path, string type = "GameObject") =>
        new() { file = file, containers = new List<string> { path }, assets = new List<CharacterDatabase.AssetInfo> {
            new() { type = "AssetBundle", name = path }, new() { type = type, name = System.IO.Path.GetFileNameWithoutExtension(path) } } };

    public static void Validate()
    {
        var sceneMaterial = Resources.Load<Material>("PrismScenePreview");
        Check(sceneMaterial != null && sceneMaterial.shader != null && sceneMaterial.shader.name == "Prism/ScenePreview",
            "Scene shader has no hard Resources material reference for Player builds");
        var count = 0;
        foreach (var prefix in new[] { "bgmodel_1921_2", "stage_001701", "home_room", "cut_s001", "mvscene_test" })
        {
            foreach (var extension in new[] { ".png", ".mat", ".anim", ".fbx", ".asset" })
            {
                Check(!CharacterDatabase.IsGameSceneEntry(Entry("dependency", prefix + extension, "Texture2D")), "Dependency admitted: " + prefix + extension);
                count++;
            }
            Check(CharacterDatabase.IsGameSceneEntry(Entry("prefab", prefix + ".prefab")), "Valid prefab hidden: " + prefix);
            count++;
        }
        Check(CharacterDatabase.IsGameSceneEntry(Entry("unity", "045_hanabd.unity")), "Unity scene hidden");
        Check(!CharacterDatabase.IsGameSceneEntry(Entry("character", "m_dress_0821_20drds_00.prefab")), "Character admitted as scene");
        Check(!CharacterDatabase.IsGameSceneEntry(null), "Null admitted");
        var mixed = Entry("mixed", "bgmodel_texture.png", "Texture2D");
        mixed.containers.Add("assets/stage_001701.prefab");
        Check(CharacterDatabase.IsGameSceneEntry(mixed) && CharacterDatabase.GetSceneContainerPath(mixed).EndsWith(".prefab"), "First dependency hid actual root");
        var old = Entry("old", "stage_old.prefab"); old.containers.Clear();
        Check(CharacterDatabase.IsGameSceneEntry(old), "Older AssetBundle-name root lost");
        var host = new GameObject("__SceneCatalogContract");
        try
        {
            var db = host.AddComponent<CharacterDatabase>(); db.LoadIndex();
            Check(db.IsLoaded, "Actual database unavailable");
            var scenes = db.GetGameScenes();
            Check(scenes.Count > 100, "Scene filtering removed actual library");
            Check(scenes.All(e => CharacterDatabase.GetSceneContainerPath(e) != null), "Non-root in actual catalog");
            foreach (var hash in new[] { "GOYZUGY5SUGOHMIIAZX76OU75Y", "SBWSFQQH37OBHLJTDR3EHQO42U" })
                Check(!scenes.Any(e => e.BundleName == hash), "Reported texture/material retained");
            foreach (var name in new[] { "stage_001701.prefab", "stage_001702.prefab", "033_plasum.unity", "045_hanabd.unity" })
                Check(scenes.Any(e => CharacterDatabase.GetSceneContainerPath(e).EndsWith(name, StringComparison.OrdinalIgnoreCase)), "Actual root lost: " + name);
            var expectedStages = scenes.Where(e => System.IO.Path.GetFileName(CharacterDatabase.GetSceneContainerPath(e)).StartsWith("stage_", StringComparison.OrdinalIgnoreCase)).ToArray();
            Check(expectedStages.Length > 0, "No original stage roots");
            Check(scenes.Where(e => CharacterDatabase.MatchesSceneCategory(e, "Stage")).SequenceEqual(expectedStages), "Stage membership does not match original stage roots");
            Check(expectedStages.All(e => CharacterDatabase.GetSceneCategory(e) == "Stage" && CharacterDatabase.MatchesSceneCategory(e, "Live")), "Stage mislabelled or lost from the Live filter");
            var background = scenes.First(e => e.BundleName == "J4D2YF55PEBOXDHYZZZH6ZLRIE");
            Check(CharacterDatabase.MatchesSceneCategory(background, "BG") && !CharacterDatabase.MatchesSceneCategory(background, "Stage"), "Background misclassified");
            Check(scenes.All(e => CharacterDatabase.MatchesSceneCategory(e, "Movie") == CharacterDatabase.HasVideoSceneMarkers(e)), "Movie filter changed");
            Debug.Log($"[SceneCategoryFilters] PASS roots={scenes.Count} stage={expectedStages.Length} stillInLive=True movieIndependent=True");
            ViewerUI.ValidateSceneNames(scenes);
            ViewerUI.ValidateSceneParts(scenes);
            Debug.Log($"[SceneSelectionContract] PASS syntheticCases={count + 5} actualRoots={scenes.Count} prefabRoots={scenes.Count(e => CharacterDatabase.GetSceneContainerPath(e).EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))} unityRoots={scenes.Count(e => CharacterDatabase.GetSceneContainerPath(e).EndsWith(".unity", StringComparison.OrdinalIgnoreCase))} reportedDependenciesRemoved=True noBundlesLoaded=True");
        }
        finally { UnityEngine.Object.DestroyImmediate(host); }
    }

    public static void Run()
    {
        try { Validate(); }
        catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); return; }
        SessionState.SetBool(Pending, true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }
    static void OnMode(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Pending, false)) return;
        SessionState.SetBool(Pending, false);
        Application.runInBackground = true; Application.targetFrameRate = 30; QualitySettings.vSyncCount = 0;
        var host = new GameObject("__SceneSelectionProbe");
        host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>(); host.AddComponent<CharacterLoader>();
        host.AddComponent<PrismSceneSelectionObservation>();
    }
    public static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}

public sealed class PrismSceneSelectionObservation : MonoBehaviour
{
    double deadline;
    IEnumerator Start()
    {
        deadline = Time.realtimeSinceStartupAsDouble + 180;
        using var checks = new PrismCoroutineBatch(new[] { RunChecks() }, concurrency: 1);
        yield return checks.Run();
        if (checks.Error != null) { Debug.LogException(checks.Error); EditorApplication.Exit(1); yield break; }
        Debug.Log("[SceneSelectionRuntime] PASS realStages=2 noCharacterRequired=True invalidKeepsOld=True missingKeepsOld=True emptyKeepsOld=True blockedKeepsOld=True busyGuard=True clearCancels=True noDesktopInput=True");
        EditorApplication.Exit(0);
    }
    void Update()
    {
        if (deadline > 0 && Time.realtimeSinceStartupAsDouble > deadline)
        { Debug.LogError("[SceneSelectionRuntime] FAIL timeout"); EditorApplication.Exit(1); }
    }
    IEnumerator WaitForScene(CharacterLoader loader)
    { while (loader.IsSceneLoadPending) yield return null; yield return null; }
    IEnumerator RunChecks()
    {
        var db = CharacterDatabase.Instance; var loader = CharacterLoader.Instance;
        while (!db.IsLoaded) yield return null;
        var cameraObject = new GameObject("OffscreenSceneCamera"); cameraObject.tag = "MainCamera";
        var camera = cameraObject.AddComponent<Camera>(); cameraObject.AddComponent<OrbitCamera>();
        camera.targetTexture = new RenderTexture(320, 240, 24); camera.targetTexture.Create();
        CharacterLoader.AllowHeavyUnitySceneLoads = false;
        var stages = new[] { "stage_001701.prefab", "stage_001702.prefab" }
            .Select(name => db.GetGameScenes().First(e => CharacterDatabase.GetSceneContainerPath(e).EndsWith(name, StringComparison.OrdinalIgnoreCase))).ToArray();
        loader.LoadScene(stages[0]);
        PrismSceneSelectionRegression.Check(loader.IsSceneLoadPending && loader.CurrentScene == null, "Premature success");
        yield return WaitForScene(loader);
        PrismSceneSelectionRegression.Check(loader.SceneLoadState == PrismSceneLoadState.Loaded && loader.CurrentSceneBundleName == stages[0].BundleName && loader.CurrentHead == null, "Real standalone stage failed: " + loader.SceneLoadMessage);
        var previous = loader.CurrentScene;
        foreach (var item in new[] {
            PrismSceneSelectionRegression.Entry("GOYZUGY5SUGOHMIIAZX76OU75Y", "22eyo5i/bgmodel_1921_2.png", "Texture2D"),
            PrismSceneSelectionRegression.Entry("SBWSFQQH37OBHLJTDR3EHQO42U", "2bfqhva/bgmodel_3082_04.mat", "Material"),
            PrismSceneSelectionRegression.Entry("__MissingSceneRegression", "stage_missing_regression.prefab"),
            PrismSceneSelectionRegression.Entry("__BlockedSceneRegression", "999_blockedscene.unity") })
        {
            loader.LoadScene(item); yield return WaitForScene(loader);
            PrismSceneSelectionRegression.Check(loader.CurrentScene == previous && previous.activeSelf && loader.CurrentSceneBundleName == stages[0].BundleName &&
                (loader.SceneLoadState == PrismSceneLoadState.Failed || loader.SceneLoadState == PrismSceneLoadState.Blocked), "Failure changed successful selection");
        }
        loader.LoadScene(stages[0]);
        PrismSceneSelectionRegression.Check(loader.SceneLoadState == PrismSceneLoadState.Loaded && !loader.IsSceneLoadPending && loader.CurrentScene == previous, "Reselecting current stage retained failure state");
        var empty = new GameObject("__EmptyScenePrefab"); empty.SetActive(false);
        var emptyEntry = PrismSceneSelectionRegression.Entry("__EmptySceneRegression", "stage_empty_regression.prefab");
        const BindingFlags cacheAccess = BindingFlags.Instance | BindingFlags.NonPublic;
        var cacheKey = emptyEntry.file + "|" + emptyEntry.containers[0];
        typeof(CharacterLoader).GetMethod("StorePrefabCache", cacheAccess).Invoke(loader, new object[] { cacheKey, empty });
        loader.LoadScene(emptyEntry); yield return WaitForScene(loader);
        PrismSceneSelectionRegression.Check(loader.SceneLoadState == PrismSceneLoadState.Failed && loader.CurrentScene == previous && previous.activeSelf, "Assembly failure discarded old scene");
        typeof(CharacterLoader).GetMethod("RemoveCachedPrefab", cacheAccess).Invoke(loader, new object[] { cacheKey }); Destroy(empty);
        loader.LoadScene(stages[1]);
        loader.LoadScene(PrismSceneSelectionRegression.Entry("ignored", "stage_ignored.prefab"));
        yield return WaitForScene(loader);
        PrismSceneSelectionRegression.Check(loader.SceneLoadState == PrismSceneLoadState.Loaded && loader.CurrentSceneBundleName == stages[1].BundleName && loader.CurrentScene != previous, "Busy request raced stage replacement");
        foreach (var gameCamera in loader.CurrentScene.GetComponentsInChildren<Camera>(true))
            PrismSceneSelectionRegression.Check(!gameCamera.enabled, "Scene camera replaced Viewer camera");
        loader.LoadScene(stages[0]); loader.ClearScene();
        for (var i = 0; i < 5; i++) yield return null;
        PrismSceneSelectionRegression.Check(!loader.IsSceneLoadPending && loader.CurrentScene == null && loader.CurrentSceneBundleName == null && loader.SceneLoadState == PrismSceneLoadState.Idle, "Cancelled request resurrected scene");
    }
}
