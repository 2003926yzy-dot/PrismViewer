using System;
using System.Collections;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

[InitializeOnLoad]
public static class BatchSceneFbxExporter
{
    const string DefaultSceneKeyword = "019_fuysos";
    static string _pendingKeyword;

    static BatchSceneFbxExporter()
    {
        var keyword = GetArg("-batchSceneFbx");
        if (string.IsNullOrEmpty(keyword))
            return;

        EditorApplication.delayCall += () => StartExport(keyword);
    }

    public static void Export019Fuysos()
    {
        StartExport(DefaultSceneKeyword);
    }

    public static void ExportSceneByKeyword()
    {
        StartExport(GetArg("-scene") ?? GetArg("-sceneKeyword") ?? DefaultSceneKeyword);
    }

    static void StartExport(string keyword)
    {
        Debug.Log($"[BatchSceneFbxExporter] Requested scene export keyword='{keyword}', isPlaying={Application.isPlaying}");

        if (!Application.isPlaying)
        {
            _pendingKeyword = keyword;
            EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.EnterPlaymode();
            return;
        }

        BeginRuntimeExport(keyword);
    }

    static void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode)
            return;

        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        BeginRuntimeExport(string.IsNullOrEmpty(_pendingKeyword) ? DefaultSceneKeyword : _pendingKeyword);
    }

    static void BeginRuntimeExport(string keyword)
    {
        var host = new GameObject("BatchSceneFbxExporterHost");
        UnityEngine.Object.DontDestroyOnLoad(host);
        var runner = host.AddComponent<BatchSceneFbxExportRunner>();
        runner.StartExport(keyword);
    }

    static string GetArg(string name)
    {
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    sealed class BatchSceneFbxExportRunner : MonoBehaviour
    {
        public void StartExport(string keyword)
        {
            StartCoroutine(ExportCoroutine(keyword));
        }

        IEnumerator ExportCoroutine(string keyword)
        {
            Debug.Log($"[BatchSceneFbxExporter] Runtime export start keyword='{keyword}'");

            var bundleManager = gameObject.AddComponent<BundleManager>();
            var db = gameObject.AddComponent<CharacterDatabase>();
            db.indexPath = Path.Combine(Application.streamingAssetsPath, "prism_asset_index.json");
            db.LoadIndex();

            var entry = db.GetGameScenes().FirstOrDefault(e => EntryMatches(e, keyword));
            if (entry == null)
            {
                Fail($"Scene entry not found: {keyword}");
                yield break;
            }

            Debug.Log($"[BatchSceneFbxExporter] Entry bundle={entry.BundleName}, names={DescribeEntry(entry)}");

            var bundle = bundleManager.LoadWithDeps(entry.BundleName);
            if (bundle == null)
            {
                Fail($"Bundle not found: {entry.BundleName}");
                yield break;
            }

            var scenePaths = bundle.GetAllScenePaths();
            if (scenePaths == null || scenePaths.Length == 0)
            {
                Fail($"Bundle has no scene paths: {entry.BundleName}");
                yield break;
            }

            var scenePath = scenePaths[0];
            Debug.Log($"[BatchSceneFbxExporter] Loading scene path: {scenePath}");
            AsyncOperation op = null;
            string sceneLoadName = null;
            foreach (var candidate in GetSceneLoadCandidates(scenePath))
            {
                Debug.Log($"[BatchSceneFbxExporter] Trying scene loadName: {candidate}");
                op = SceneManager.LoadSceneAsync(candidate, LoadSceneMode.Additive);
                if (op != null)
                {
                    sceneLoadName = candidate;
                    break;
                }
            }
            if (op == null)
            {
                Fail($"LoadSceneAsync returned null for all candidates: {scenePath}");
                yield break;
            }

            var start = Time.realtimeSinceStartup;
            while (!op.isDone)
            {
                if (Time.realtimeSinceStartup - start > 120f)
                {
                    Fail($"Timed out loading scene: {scenePath}");
                    yield break;
                }
                yield return null;
            }

            yield return null;
            yield return null;

            var scene = SceneManager.GetSceneByName(sceneLoadName);
            if (!scene.IsValid())
                scene = SceneManager.GetSceneByPath(scenePath);
            if (!scene.IsValid())
                scene = SceneManager.GetSceneByName(Path.GetFileNameWithoutExtension(scenePath));
            if (!scene.IsValid() || !scene.isLoaded)
            {
                Fail($"Loaded scene handle invalid: {scenePath}");
                yield break;
            }

            var root = new GameObject("Scene_" + Path.GetFileNameWithoutExtension(GetSceneName(entry) ?? scenePath));
            foreach (var sceneRoot in scene.GetRootGameObjects())
            {
                if (sceneRoot != null && sceneRoot != root)
                    sceneRoot.transform.SetParent(root.transform, true);
            }

            yield return null;

            var rendererCount = root.GetComponentsInChildren<Renderer>(true).Length;
            var mfCount = root.GetComponentsInChildren<MeshFilter>(true).Length;
            var smrCount = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length;
            Debug.Log($"[BatchSceneFbxExporter] Export root={root.name}, renderers={rendererCount}, MF={mfCount}, SMR={smrCount}");

            FbxExporter.ExportCurrentModel(root);
            Debug.Log("[BatchSceneFbxExporter] Export request finished");

            yield return null;
            EditorApplication.Exit(0);
        }

        static void Fail(string message)
        {
            Debug.LogError($"[BatchSceneFbxExporter] Failed: {message}");
            EditorApplication.Exit(1);
        }

        static bool EntryMatches(CharacterDatabase.BundleEntry entry, string keyword)
        {
            if (entry == null || string.IsNullOrEmpty(keyword)) return false;
            if (!string.IsNullOrEmpty(entry.file) && entry.file.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (entry.containers != null && entry.containers.Any(x => !string.IsNullOrEmpty(x) && x.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0))
                return true;
            if (entry.assets != null && entry.assets.Any(x => !string.IsNullOrEmpty(x?.name) && x.name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0))
                return true;
            return false;
        }

        static string DescribeEntry(CharacterDatabase.BundleEntry entry)
        {
            if (entry == null) return "";
            var containers = entry.containers != null ? string.Join(",", entry.containers.Take(4)) : "";
            var assets = entry.assets != null ? string.Join(",", entry.assets.Where(a => a != null).Select(a => a.name).Take(4)) : "";
            return $"containers=[{containers}] assets=[{assets}]";
        }

        static string GetSceneName(CharacterDatabase.BundleEntry entry)
        {
            if (entry?.containers != null)
                foreach (var name in entry.containers)
                    if (!string.IsNullOrEmpty(name) && name.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                        return name;
            if (entry?.assets != null)
                foreach (var asset in entry.assets)
                    if (!string.IsNullOrEmpty(asset?.name) && asset.name.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                        return asset.name;
            return entry?.file;
        }

        static string[] GetSceneLoadCandidates(string scenePath)
        {
            var fileName = Path.GetFileName(scenePath);
            var noExt = Path.GetFileNameWithoutExtension(scenePath);
            return new[] { scenePath, fileName, noExt }
                .Where(x => !string.IsNullOrEmpty(x))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }
}
