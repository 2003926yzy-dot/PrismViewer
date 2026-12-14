using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using UnityEngine;

public sealed class BundleManager : MonoBehaviour
{
    public const int MaxAsyncBundleLoads = 4;
    public static BundleManager Instance { get; private set; }
    public IEnumerable<AssetBundle> LoadedBundles => loaded.Values;
    public bool IsDepMapReady => _depMapLoaded;

    [Header("Paths")]
    [Tooltip("Leave empty to read the installed game's LocalLow download cache directly.")]
    public string bundleRoot = "";
    public string gameInstallRoot = PrismGameResourcePaths.DefaultGameInstallRoot;
    public string[] extraBundleRoots = new string[0];
    public string depMapPath = "PrismData/prism_dep_map.json";
    public string EffectiveBundleRoot => string.IsNullOrWhiteSpace(bundleRoot)
        ? PrismGameResourcePaths.DefaultDownloadRoot : bundleRoot;
    public string InstalledBundleRoot => PrismGameResourcePaths.InstallationBundleRoot(gameInstallRoot);
    public int ResolvedBundleCount => resolvedLocations.Count;
    public int WrappedBundleCount { get; private set; }
    public int AliasedBundleCount { get; private set; }
    public int MissingBundleCount => missingBundles.Count;

    readonly Dictionary<string, AssetBundle> loaded = new Dictionary<string, AssetBundle>();
    readonly Dictionary<string, PrismGameResourcePaths.BundleLocation> resolvedLocations = new Dictionary<string, PrismGameResourcePaths.BundleLocation>();
    readonly HashSet<string> missingBundles = new HashSet<string>();
    readonly Dictionary<string, string> gameBundleAliases = new Dictionary<string, string>();
    bool aliasesLoaded;
    readonly Dictionary<string, int> retainCounts = new Dictionary<string, int>();
    readonly HashSet<string> externallyLoaded = new HashSet<string>();
    readonly Dictionary<string, AssetBundleCreateRequest> pendingLoads = new Dictionary<string, AssetBundleCreateRequest>();
    readonly Dictionary<string, List<string>> depMap = new Dictionary<string, List<string>>();
    readonly object _depMapLock = new object();
    bool _depMapLoaded;
    bool _depMapLoading;
    Task<int> _depMapTask;

    void Awake()
    {
        Instance = this;
        var args = Environment.GetCommandLineArgs();
        if (Array.IndexOf(args, "-prismGameRoot") < 0 &&
            (string.IsNullOrWhiteSpace(gameInstallRoot) || gameInstallRoot == PrismGameResourcePaths.DefaultGameInstallRoot))
            gameInstallRoot = PrismGameResourcePaths.DetectInstallRoot();
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "-prismBundleRoot") bundleRoot = args[++i];
            else if (args[i] == "-prismGameRoot") gameInstallRoot = args[++i];
        }
        Debug.Log($"[BundleMgr] Direct game resources: downloads={EffectiveBundleRoot}; installation={InstalledBundleRoot}; extraRoots={extraBundleRoots?.Length ?? 0}; readOnly=True");
        if (Application.isPlaying)
            BeginPreloadDepMap();
    }

    public void BeginPreloadDepMap()
    {
        if (_depMapLoaded || _depMapLoading)
            return;

        _depMapLoading = true;
        var path = PrismDataPaths.Resolve(depMapPath);
        _depMapTask = Task.Run(() =>
        {
            try
            {
                var map = ParseDepMapFile(path);
                lock (_depMapLock)
                {
                    depMap.Clear();
                    foreach (var kv in map)
                        depMap[kv.Key] = kv.Value;
                    _depMapLoaded = true;
                    _depMapLoading = false;
                }
                return map.Count;
            }
            catch (Exception ex)
            {
                lock (_depMapLock)
                {
                    _depMapLoaded = true;
                    _depMapLoading = false;
                }
                Debug.LogWarning("[BundleMgr] Dep map background load failed: " + ex.Message);
                return 0;
            }
        });

        _depMapTask.ContinueWith(t =>
        {
            var count = 0;
            try
            {
                if (t.Status == TaskStatus.RanToCompletion)
                    count = t.Result;
            }
            catch
            {
                // ignore
            }
            Debug.Log("[BundleMgr] Dep map ready: " + count + " entries (background)");
        }, TaskScheduler.Default);
    }

    void EnsureDepMap()
    {
        if (_depMapLoaded)
            return;

        // Never hard-block the main thread for long. Prefer background preload;
        // short wait only, then proceed without deps (still loads the root bundle).
        if (_depMapTask != null && !_depMapTask.IsCompleted)
        {
            try { _depMapTask.Wait(50); }
            catch { /* ignore */ }
            if (_depMapLoaded)
                return;

            // Soft miss: skip dependency walk this call. Background task will finish soon.
            // LoadOnly paths still work; first body may miss a few shared deps until map ready.
            Debug.LogWarning("[BundleMgr] Dep map not ready yet; loading without full deps this frame.");
            return;
        }

        if (_depMapLoaded)
            return;

        // No background task: do a one-shot sync load (binary is fast).
        _depMapLoaded = true;
        LoadDepMapSync();
    }

    /// <summary>Optional soft wait for UI coroutines that can yield frames.</summary>
    public bool WaitForDepMap(int timeoutMs = 500)
    {
        if (_depMapLoaded)
            return true;
        BeginPreloadDepMap();
        if (_depMapTask == null)
        {
            EnsureDepMap();
            return _depMapLoaded;
        }
        try { _depMapTask.Wait(System.Math.Max(0, timeoutMs)); }
        catch { /* ignore */ }
        return _depMapLoaded;
    }

    void LoadDepMapSync()
    {
        var path = PrismDataPaths.Resolve(depMapPath);
        var map = ParseDepMapFile(path);
        lock (_depMapLock)
        {
            depMap.Clear();
            foreach (var kv in map)
                depMap[kv.Key] = kv.Value;
        }
        Debug.Log("[BundleMgr] Dep map: " + depMap.Count + " entries");
    }

    static Dictionary<string, List<string>> ParseDepMapFile(string resolvedDepMapPath)
    {
        var result = new Dictionary<string, List<string>>();
        if (string.IsNullOrEmpty(resolvedDepMapPath) || !File.Exists(resolvedDepMapPath))
            return result;

        var cachePath = resolvedDepMapPath + ".bin";
        if (TryLoadDepMapBinary(cachePath, out var cached) && cached != null && cached.Count > 0)
        {
            ApplyVerifiedDependencyAdditions(resolvedDepMapPath, cached);
            return cached;
        }

        var json = File.ReadAllText(resolvedDepMapPath).Trim();
        if (json.Length < 3)
            return result;

        if (json[0] == '{')
            json = json.Substring(1, json.Length - 2);

        var i = 0;
        while (i < json.Length)
        {
            var ks = json.IndexOf('"', i);
            if (ks < 0) break;
            var ke = json.IndexOf('"', ks + 1);
            if (ke < 0) break;
            var key = json.Substring(ks + 1, ke - ks - 1);

            var arrStart = json.IndexOf('[', ke);
            if (arrStart < 0) break;
            var arrEnd = json.IndexOf(']', arrStart);
            if (arrEnd < 0) break;

            var arrContent = json.Substring(arrStart + 1, arrEnd - arrStart - 1);
            var deps = new List<string>();
            var j = 0;
            while (j < arrContent.Length)
            {
                var vs = arrContent.IndexOf('"', j);
                if (vs < 0) break;
                var ve = arrContent.IndexOf('"', vs + 1);
                if (ve < 0) break;
                deps.Add(arrContent.Substring(vs + 1, ve - vs - 1));
                j = ve + 1;
            }

            if (deps.Count > 0)
                result[key] = deps;
            i = arrEnd + 1;
        }

        TrySaveDepMapBinary(cachePath, result);
        ApplyVerifiedDependencyAdditions(resolvedDepMapPath, result);
        return result;
    }

    // Current-game serialized CAB references can add dependencies absent from
    // the older extracted index. Apply verified additions even on binary hits.
    static void ApplyVerifiedDependencyAdditions(string mapPath, Dictionary<string, List<string>> map)
    {
        var path = Path.Combine(Path.GetDirectoryName(mapPath) ?? "", "prism_game_dependency_additions.tsv");
        if (!File.Exists(path)) return;
        var added = 0;
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#")) continue;
            var cells = line.Split('\t');
            if (cells.Length < 2 || cells[0] == "bundle") continue;
            if (!map.TryGetValue(cells[0], out var deps)) map[cells[0]] = deps = new List<string>();
            if (!deps.Contains(cells[1])) { deps.Add(cells[1]); added++; }
        }
        Debug.Log($"[BundleMgr] Verified current-game dependency additions: {added}");
    }

    static bool TryLoadDepMapBinary(string path, out Dictionary<string, List<string>> map)
    {
        map = null;
        try
        {
            if (!File.Exists(path))
                return false;

            using (var fs = File.OpenRead(path))
            using (var br = new BinaryReader(fs))
            {
                var magic = br.ReadInt32();
                if (magic != 0x50444550)
                    return false;
                var ver = br.ReadInt32();
                if (ver != 1)
                    return false;
                var count = br.ReadInt32();
                if (count < 0 || count > 5000000)
                    return false;

                map = new Dictionary<string, List<string>>(count);
                for (var i = 0; i < count; i++)
                {
                    var key = br.ReadString();
                    var n = br.ReadInt32();
                    var list = new List<string>(Math.Max(0, n));
                    for (var j = 0; j < n; j++)
                        list.Add(br.ReadString());
                    map[key] = list;
                }
            }
            return true;
        }
        catch
        {
            map = null;
            return false;
        }
    }

    static void TrySaveDepMapBinary(string path, Dictionary<string, List<string>> map)
    {
        try
        {
            if (map == null || map.Count == 0)
                return;

            var tmp = path + ".tmp";
            using (var fs = File.Create(tmp))
            using (var bw = new BinaryWriter(fs))
            {
                bw.Write(0x50444550);
                bw.Write(1);
                bw.Write(map.Count);
                foreach (var kv in map)
                {
                    bw.Write(kv.Key ?? "");
                    var list = kv.Value;
                    bw.Write(list != null ? list.Count : 0);
                    if (list == null)
                        continue;
                    foreach (var d in list)
                        bw.Write(d ?? "");
                }
            }

            if (File.Exists(path))
                File.Delete(path);
            File.Move(tmp, path);
        }
        catch
        {
            // ignore cache write failures
        }
    }

    /// <summary>Load one bundle file only (no dependency walk). Use for icons/textures.</summary>
    public AssetBundle LoadOnly(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return null;
        if (loaded.TryGetValue(fileName, out var existing))
            return RetainLoadedBundle(fileName, existing, false);

        var alreadyLoaded = FindAlreadyLoadedBundle(fileName, null);
        if (alreadyLoaded != null)
        {
            return RetainLoadedBundle(fileName, alreadyLoaded, true);
        }

        if (!TryResolveBundle(fileName, out var source))
            return null;
        var ab = AssetBundle.LoadFromFile(source.Path, 0, source.Offset);
        if (ab == null)
            ab = FindAlreadyLoadedBundle(fileName, source.Path);
        if (ab != null)
            RetainLoadedBundle(fileName, ab, false);
        return ab;
    }

    public AssetBundle LoadWithDeps(string fileName)
    {
        EnsureDepMap();
        LoadDepsRecursive(fileName, new HashSet<string>(), spreadYield: false);
        return Load(fileName);
    }

    /// <summary>
    /// Game-style: load root + deps without blocking a whole frame on every dep.
    /// Yields between dependency files when spread is requested by coroutines.
    /// </summary>
    public IEnumerator LoadWithDepsAsync(string fileName, System.Action<AssetBundle> onDone, bool spreadDeps = true)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            onDone?.Invoke(null);
            yield break;
        }

        if (loaded.TryGetValue(fileName, out var existingRoot) && existingRoot != null && HasDepsLoaded(fileName))
        {
            onDone?.Invoke(existingRoot);
            yield break;
        }

        // Soft-wait a few frames for dep map instead of hard Wait().
        if (!_depMapLoaded)
        {
            BeginPreloadDepMap();
            for (var i = 0; i < 30 && !_depMapLoaded; i++)
                yield return null;
        }

        if (_depMapLoaded)
        {
            var deps = new List<string>();
            CollectDepsRecursive(fileName, new HashSet<string>(), deps);
            var remaining = new HashSet<string>(deps.FindAll(dep => !loaded.ContainsKey(dep)));
            var active = new HashSet<string>();
            while (remaining.Count > 0 || active.Count > 0)
            {
                var started = 0;
                foreach (var dep in deps)
                {
                    if (active.Count >= 4 || started >= (spreadDeps ? 2 : 4)) break;
                    if (!remaining.Contains(dep)) continue;
                    var ready = true;
                    if (depMap.TryGetValue(dep, out var children))
                        foreach (var child in children)
                            if (remaining.Contains(child) || active.Contains(child))
                            {
                                ready = false;
                                break;
                            }
                    if (!ready) continue;
                    remaining.Remove(dep);
                    active.Add(dep);
                    started++;
                    var current = dep;
                    StartCoroutine(LoadOnlyAsync(current, _ => active.Remove(current)));
                }
                // A cyclic metadata edge must not hang loading forever. This
                // follows the existing post-order fallback for that package.
                if (started == 0 && active.Count == 0 && remaining.Count > 0)
                    foreach (var dep in deps)
                    {
                        if (!remaining.Remove(dep)) continue;
                        active.Add(dep);
                        var current = dep;
                        StartCoroutine(LoadOnlyAsync(current, _ => active.Remove(current)));
                        break;
                    }
                if (remaining.Count > 0 || active.Count > 0)
                    yield return null;
            }
        }

        AssetBundle root = null;
        yield return LoadOnlyAsync(fileName, ab => root = ab);
        onDone?.Invoke(root);
    }

    public IEnumerator LoadOnlyAsync(string fileName, System.Action<AssetBundle> onDone)
    {
        ReapCompletedAsyncLoads();
        if (string.IsNullOrEmpty(fileName))
        {
            onDone?.Invoke(null);
            yield break;
        }

        if (loaded.TryGetValue(fileName, out var existing) && existing != null)
        {
            onDone?.Invoke(RetainLoadedBundle(fileName, existing, false));
            yield break;
        }

        var alreadyLoaded = FindAlreadyLoadedBundle(fileName, null);
        if (alreadyLoaded != null)
        {
            onDone?.Invoke(RetainLoadedBundle(fileName, alreadyLoaded, true));
            yield break;
        }

        if (!TryResolveBundle(fileName, out var source))
        {
            onDone?.Invoke(null);
            yield break;
        }

        // Catalog aliases can address the same installed file. Unity refuses
        // to open a second bundle with the same serialized CAB.
        foreach (var pair in loaded)
        {
            if (pair.Value == null || !resolvedLocations.TryGetValue(pair.Key, out var prior) ||
                prior.Offset != source.Offset || !string.Equals(prior.Path, source.Path, StringComparison.OrdinalIgnoreCase))
                continue;
            onDone?.Invoke(RetainLoadedBundle(fileName, pair.Value, true));
            yield break;
        }

        // A cancelled part load can leave native async IO in flight. Share it
        // with a subsequent request instead of opening the same bundle twice.
        // Several outfit parts may prefetch together. Bound native I/O globally,
        // not four requests per part, while still sharing in-flight requests.
        AssetBundleCreateRequest req;
        while (!pendingLoads.TryGetValue(fileName, out req) && pendingLoads.Count >= MaxAsyncBundleLoads)
        {
            yield return null;
            ReapCompletedAsyncLoads();
            if (loaded.TryGetValue(fileName, out var completed) && completed != null)
            { onDone?.Invoke(RetainLoadedBundle(fileName, completed, false)); yield break; }
        }
        if (!pendingLoads.TryGetValue(fileName, out req))
        {
            req = AssetBundle.LoadFromFileAsync(source.Path, 0, source.Offset);
            pendingLoads[fileName] = req;
        }
        while (req != null && !req.isDone)
            yield return null;

        if (pendingLoads.TryGetValue(fileName, out var pending) && pending == req)
            pendingLoads.Remove(fileName);

        var ab = req != null ? req.assetBundle : null;
        if (ab == null)
            ab = FindAlreadyLoadedBundle(fileName, source.Path);
        if (ab != null)
            RetainLoadedBundle(fileName, ab, false);
        onDone?.Invoke(ab);
    }

    void ReapCompletedAsyncLoads()
    {
        // A cancelled coroutine may no longer own its native request. Completed
        // requests still need publishing/removing or a bounded pool could fill
        // permanently with abandoned work after rapid outfit changes.
        List<string> completed = null;
        foreach (var pair in pendingLoads)
            if (pair.Value == null || pair.Value.isDone)
            { completed ??= new List<string>(); completed.Add(pair.Key); }
        if (completed == null) return;
        foreach (var key in completed)
        {
            var request = pendingLoads[key]; pendingLoads.Remove(key);
            var bundle = request != null ? request.assetBundle : null;
            if (bundle != null) RetainLoadedBundle(key, bundle, false);
        }
    }

    bool HasDepsLoaded(string fileName)
    {
        if (!_depMapLoaded)
            return true; // unknown deps; treat root cache as enough
        if (!depMap.TryGetValue(fileName, out var deps) || deps == null)
            return true;
        foreach (var d in deps)
        {
            if (string.IsNullOrEmpty(d))
                continue;
            if (!loaded.ContainsKey(d))
                return false;
        }
        return true;
    }

    void CollectDepsRecursive(string fileName, HashSet<string> visited, List<string> ordered)
    {
        if (string.IsNullOrEmpty(fileName) || !visited.Add(fileName))
            return;
        if (!depMap.TryGetValue(fileName, out var deps) || deps == null)
            return;
        foreach (var dep in deps)
        {
            // A dependency can occur under several parents. Visit/load it only
            // once, preserving post-order so its own dependencies load first.
            if (string.IsNullOrEmpty(dep) || visited.Contains(dep))
                continue;
            CollectDepsRecursive(dep, visited, ordered);
            ordered.Add(dep);
        }
    }

    public bool TryGetDependencies(string fileName, out List<string> deps)
    {
        EnsureDepMap();
        deps = null;
        if (string.IsNullOrEmpty(fileName))
            return false;
        if (!depMap.TryGetValue(fileName, out var found) || found == null || found.Count == 0)
            return false;
        deps = new List<string>(found);
        return true;
    }

    void LoadDepsRecursive(string fileName, HashSet<string> visited)
    {
        LoadDepsRecursive(fileName, visited, false);
    }

    void LoadDepsRecursive(string fileName, HashSet<string> visited, bool spreadYield)
    {
        if (!visited.Add(fileName))
            return;
        if (!depMap.TryGetValue(fileName, out var deps) || deps == null)
            return;
        foreach (var dep in deps)
        {
            if (string.IsNullOrEmpty(dep) || visited.Contains(dep))
                continue;
            LoadDepsRecursive(dep, visited, spreadYield);
            Load(dep);
        }
    }

    public AssetBundle Load(string fileName)
    {
        return LoadOnly(fileName);
    }

    AssetBundle RetainLoadedBundle(string fileName, AssetBundle ab, bool external)
    {
        if (string.IsNullOrEmpty(fileName) || ab == null)
            return ab;

        loaded[fileName] = ab;
        if (external)
            externallyLoaded.Add(fileName);

        if (!retainCounts.TryGetValue(fileName, out var count) || count < 0)
            count = 0;
        retainCounts[fileName] = count + 1;
        return ab;
    }

    static AssetBundle FindAlreadyLoadedBundle(string fileName, string path)
    {
        if (RecoveredPrismOriginalShaders.TryGetLoadedSourceBundle(fileName, out var recovered))
            return recovered;
        var normalizedFile = (fileName ?? "").Replace('\\', '/');
        var normalizedPath = (path ?? "").Replace('\\', '/');
        foreach (var bundle in AssetBundle.GetAllLoadedAssetBundles())
        {
            if (bundle == null)
                continue;
            var name = (bundle.name ?? "").Replace('\\', '/');
            if (string.Equals(name, normalizedFile, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, normalizedPath, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("/" + normalizedFile, StringComparison.OrdinalIgnoreCase))
                return bundle;
        }
        return null;
    }

    public bool TryResolveBundle(string fileName, out PrismGameResourcePaths.BundleLocation location)
    {
        location = default;
        if (string.IsNullOrEmpty(fileName)) return false;
        if (resolvedLocations.TryGetValue(fileName, out location)) return true;

        if (PrismGameResourcePaths.TryFind(EffectiveBundleRoot, fileName, out location, out var error) ||
            PrismGameResourcePaths.TryFind(InstalledBundleRoot, fileName, out location, out error))
            return RememberBundleLocation(fileName, location);
        EnsureGameBundleAliases();
        if (gameBundleAliases.TryGetValue(fileName, out var gameFile) &&
            (PrismGameResourcePaths.TryFind(EffectiveBundleRoot, gameFile, out location, out error) ||
             PrismGameResourcePaths.TryFind(InstalledBundleRoot, gameFile, out location, out error)))
        {
            AliasedBundleCount++;
            if (AliasedBundleCount <= 3)
                Debug.Log($"[BundleMgr] Exact-CAB catalog mapping {fileName} -> {gameFile}; source={location.Path}");
            return RememberBundleLocation(fileName, location);
        }
        if (extraBundleRoots != null)
        {
            foreach (var root in extraBundleRoots)
            {
                if (PrismGameResourcePaths.TryFind(root, fileName, out location, out var extraError))
                    return RememberBundleLocation(fileName, location);
                error = extraError ?? error;
            }
        }
        if (missingBundles.Add(fileName) && missingBundles.Count <= 20)
            Debug.LogWarning($"[BundleMgr] Game resource unavailable: {fileName}. {error ?? "Not present in the installed/downloaded game data; download the relevant content in the game. No external-drive fallback."}");
        return false;
    }

    void EnsureGameBundleAliases()
    {
        if (aliasesLoaded) return;
        aliasesLoaded = true;
        var path = PrismDataPaths.File("prism_game_bundle_aliases.tsv");
        if (!File.Exists(path)) return;
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrEmpty(line) || line[0] == '#') continue;
                var columns = line.Split('\t');
                if (columns.Length >= 3 && columns[2].StartsWith("CAB-", StringComparison.Ordinal))
                    gameBundleAliases[columns[0]] = columns[1];
            }
            Debug.Log($"[BundleMgr] Exact-CAB game catalog compatibility entries={gameBundleAliases.Count}");
        }
        catch (IOException ex) { Debug.LogWarning("[BundleMgr] Game catalog compatibility map unavailable: " + ex.Message); }
    }

    bool RememberBundleLocation(string fileName, PrismGameResourcePaths.BundleLocation location)
    {
        resolvedLocations[fileName] = location;
        missingBundles.Remove(fileName);
        if (location.Offset > 0) WrappedBundleCount++;
        if (resolvedLocations.Count <= 3)
            Debug.Log($"[BundleMgr] Source file={location.Path}; offset={location.Offset}; directFileIO=True");
        return true;
    }

    public void Unload(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return;
        if (!loaded.TryGetValue(fileName, out var ab) || ab == null)
            return;

        if (retainCounts.TryGetValue(fileName, out var count) && count > 1)
        {
            retainCounts[fileName] = count - 1;
            return;
        }

        loaded.Remove(fileName);
        retainCounts.Remove(fileName);

        if (externallyLoaded.Remove(fileName))
            return;

        foreach (var kv in loaded)
        {
            if (kv.Value == ab)
                return;
        }

        ab.Unload(true);
    }

    public void UnloadAll()
    {
        var unloaded = new HashSet<AssetBundle>();
        foreach (var kv in loaded)
        {
            if (kv.Value == null || externallyLoaded.Contains(kv.Key) || unloaded.Contains(kv.Value))
                continue;
            kv.Value.Unload(true);
            unloaded.Add(kv.Value);
        }
        loaded.Clear();
        retainCounts.Clear();
        externallyLoaded.Clear();
    }
}
