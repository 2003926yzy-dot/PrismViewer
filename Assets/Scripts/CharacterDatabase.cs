// Anti-freeze CharDB v3.1
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// Asset-bundle index for the viewer.
/// Play-mode freezes were caused by loading ~126k full-index entries + regex map build on the main thread.
/// Cache v3 stores a slim viewer-relevant subset and a prebuilt character map.
/// </summary>
public sealed class CharacterDatabase : MonoBehaviour
{
    public static CharacterDatabase Instance { get; private set; }

    public string indexPath = "";
    /// <summary>When true, skip full JSON parse if a valid binary cache exists.</summary>
    public bool useIndexDiskCache = true;
    /// <summary>
    /// Load index off the main thread during Play.  Disabled by default in the
    /// standalone viewer because some Windows/Unity player launches can leave
    /// the Task-based cache reader pending for a long time, which looks like a
    /// dead UI.  The binary cache path is small enough to read synchronously.
    /// </summary>
    public bool loadAsyncInPlayMode = false;
    /// <summary>Keep only viewer-useful entries (char models, anims, scenes). Greatly reduces freeze risk.</summary>
    public bool slimViewerEntries = true;

    const int CacheVersion = 4;
    const string CacheFileName = "prism_asset_index.cache";

    public List<BundleEntry> AllEntries { get; private set; } = new();
    List<BundleEntry> _cachedGameScenes;
    public Dictionary<string, List<BundleEntry>> ByCharacter { get; private set; } = new();
    public bool IsLoaded { get; private set; }
    public bool IsLoading { get; private set; }
    public event Action OnDatabaseLoaded;

    void Awake()
    {
        if (Instance != null) { Destroy(gameObject); return; }
        Instance = this;
        if (Application.isPlaying)
            DontDestroyOnLoad(gameObject);
    }

    void Start()
    {
        if (Application.isPlaying && loadAsyncInPlayMode)
            StartCoroutine(LoadIndexAsyncRoutine());
        else
            LoadIndex();
    }

    public void LoadIndex()
    {
        if (IsLoading)
            return;

        var path = ResolveIndexPath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Debug.LogError($"[CharDB] Missing: {path}");
            return;
        }

        IsLoading = true;
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = LoadIndexCore(path, forceJson: !useIndexDiskCache);
            ApplyLoadResult(result, sw);
        }
        finally
        {
            IsLoading = false;
        }
    }

    IEnumerator LoadIndexAsyncRoutine()
    {
        if (IsLoaded || IsLoading)
            yield break;

        var path = ResolveIndexPath();
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            Debug.LogError($"[CharDB] Missing: {path}");
            yield break;
        }

        IsLoading = true;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        LoadResult result = null;
        Exception error = null;
        Debug.Log("[CharDB] Loading index (async, binary cache preferred)...");

        // Prefer pure binary cache load off main thread (no Unity API).
        // JsonUtility is NOT thread-safe — fall back to sync main-thread parse on cache miss.
        if (useIndexDiskCache)
        {
            var task = Task.Run(() =>
            {
                try
                {
                    if (TryLoadBinaryCache(path, out var entries, out var prebuiltMap, out var cacheVersion))
                    {
                        var r = new LoadResult { loadedFromCache = true, cacheVersion = cacheVersion, sourcePath = path };
                        var before = entries.Count;
                        if (slimViewerEntries && cacheVersion < CacheVersion)
                            entries = FilterViewerRelevantEntries(entries);
                        r.droppedBySlim = Math.Max(0, before - entries.Count);

                        if (cacheVersion >= CacheVersion && prebuiltMap != null && r.droppedBySlim == 0)
                        {
                            var map = new Dictionary<string, List<BundleEntry>>(prebuiltMap.Count);
                            foreach (var kv in prebuiltMap)
                            {
                                var list = new List<BundleEntry>(kv.Value.Count);
                                foreach (var idx in kv.Value)
                                {
                                    if (idx >= 0 && idx < entries.Count)
                                        list.Add(entries[idx]);
                                }
                                map[kv.Key] = list;
                            }
                            r.entries = entries;
                            r.byCharacter = map;
                            r.needsCacheRewrite = false;
                        }
                        else
                        {
                            r.entries = entries;
                            r.byCharacter = BuildCharacterMapFromEntries(entries);
                            r.needsCacheRewrite = true;
                        }
                        return r;
                    }
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                return null;
            });

            while (!task.IsCompleted)
                yield return null;

            if (error != null)
                Debug.LogWarning($"[CharDB] Async cache load error: {error.Message}");
            result = task.Result;
        }

        if (result == null)
        {
            // Main-thread JSON fallback (or forced rebuild).
            try { result = LoadIndexCore(path, forceJson: true); }
            catch (Exception ex)
            {
                IsLoading = false;
                Debug.LogError($"[CharDB] Load failed: {ex.Message}");
                yield break;
            }
        }

        IsLoading = false;
        ApplyLoadResult(result, sw);
    }

    public void RebuildIndexCache()
    {
        useIndexDiskCache = false;
        LoadIndex();
        useIndexDiskCache = true;
    }

    LoadResult LoadIndexCore(string path, bool forceJson)
    {
        var result = new LoadResult();
        List<BundleEntry> entries = null;
        Dictionary<string, List<int>> prebuiltMap = null;
        var loadedFromCache = false;

        if (!forceJson && useIndexDiskCache && TryLoadBinaryCache(path, out entries, out prebuiltMap, out var cacheVersion))
        {
            loadedFromCache = true;
            result.cacheVersion = cacheVersion;
        }
        else
        {
            var json = File.ReadAllText(path, Encoding.UTF8);
            var wrapper = JsonUtility.FromJson<IndexWrapper>("{\"entries\":" + json + "}");
            entries = wrapper.entries ?? new List<BundleEntry>();
            prebuiltMap = null;
            result.cacheVersion = 0;
        }

        var beforeSlim = entries.Count;
        // v3 cache is already viewer-slim; skip re-filter for first-frame speed.
        if (slimViewerEntries && !(loadedFromCache && result.cacheVersion >= CacheVersion))
            entries = FilterViewerRelevantEntries(entries);
        result.droppedBySlim = Math.Max(0, beforeSlim - entries.Count);

        Dictionary<string, List<BundleEntry>> map;
        if (loadedFromCache && result.cacheVersion >= CacheVersion && prebuiltMap != null && result.droppedBySlim == 0)
        {
            map = new Dictionary<string, List<BundleEntry>>(prebuiltMap.Count);
            foreach (var kv in prebuiltMap)
            {
                var list = new List<BundleEntry>(kv.Value.Count);
                foreach (var idx in kv.Value)
                {
                    if (idx >= 0 && idx < entries.Count)
                        list.Add(entries[idx]);
                }
                map[kv.Key] = list;
            }
        }
        else
        {
            map = BuildCharacterMapFromEntries(entries);
        }

        // File write happens on main thread in ApplyLoadResult (async path uses Task.Run).
        result.entries = entries;
        result.byCharacter = map;
        result.loadedFromCache = loadedFromCache;
        result.needsCacheRewrite = useIndexDiskCache && (
            !loadedFromCache
            || result.cacheVersion < CacheVersion
            || result.droppedBySlim > 0
            || prebuiltMap == null);
        result.sourcePath = path;
        return result;
    }

    void ApplyLoadResult(LoadResult result, System.Diagnostics.Stopwatch sw)
    {
        if (result == null)
            return;

        AllEntries = result.entries ?? new List<BundleEntry>();
        ByCharacter = result.byCharacter ?? new Dictionary<string, List<BundleEntry>>();
        ApplyVerifiedModelPartAdditions();
        _cachedGameScenes = null;
        IsLoaded = true;
        sw.Stop();

        if (result.needsCacheRewrite && !string.IsNullOrEmpty(result.sourcePath))
            TrySaveBinaryCache(result.sourcePath, AllEntries, ByCharacter);

        var mode = result.loadedFromCache ? "binary-cache" : "json";
        if (result.droppedBySlim > 0)
            mode += "+slim";
        if (result.cacheVersion >= CacheVersion && result.droppedBySlim == 0)
            mode += "-v3";
        Debug.Log(
            $"[CharDB] {AllEntries.Count} entries, {ByCharacter.Count} characters, " +
            $"{sw.ElapsedMilliseconds}ms via {mode}" +
            (result.droppedBySlim > 0 ? $" (dropped {result.droppedBySlim})" : ""));
        OnDatabaseLoaded?.Invoke();
    }

    string ResolveIndexPath()
    {
        if (!string.IsNullOrEmpty(indexPath) && File.Exists(indexPath))
            return indexPath;

        var candidates = new[]
        {
            Path.Combine(Application.streamingAssetsPath, "prism_asset_index.json"),
            Path.Combine(Application.persistentDataPath, "prism_asset_index.json"),
        };

        foreach (var p in candidates)
            if (File.Exists(p)) return p;

        return indexPath;
    }

    string ResolveCachePath(string sourcePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(sourcePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                return Path.Combine(dir, CacheFileName);
        }
        catch { /* ignore */ }
        return Path.Combine(Application.persistentDataPath, CacheFileName);
    }

    bool TryLoadBinaryCache(
        string sourcePath,
        out List<BundleEntry> entries,
        out Dictionary<string, List<int>> prebuiltMapIndices,
        out int loadedVersion)
    {
        entries = null;
        prebuiltMapIndices = null;
        loadedVersion = 0;
        try
        {
            var cachePath = ResolveCachePath(sourcePath);
            if (!File.Exists(cachePath))
                return false;

            var srcInfo = new FileInfo(sourcePath);
            // Buffer whole cache in memory — avoids thousands of tiny OS reads and
            // is much faster when Windows Defender / antivirus is scanning the build folder.
            var bytes = File.ReadAllBytes(cachePath);
            using var ms = new MemoryStream(bytes, writable: false);
            using var br = new BinaryReader(ms, Encoding.UTF8);

            var version = br.ReadInt32();
            // Reuse v2/v3 entries while regenerating the character map.
            if (version < 2 || version > CacheVersion)
                return false;

            var srcLen = br.ReadInt64();
            var srcTicks = br.ReadInt64();
            if (srcLen != srcInfo.Length)
                return false;
            // Tick mismatch is OK for offline-built caches; do not log (was noisy).

            var count = br.ReadInt32();
            if (count < 0 || count > 5_000_000)
                return false;

            var list = new List<BundleEntry>(count);
            for (var i = 0; i < count; i++)
            {
                list.Add(new BundleEntry
                {
                    file = br.ReadString(),
                    containers = ReadStringList(br),
                    assets = ReadAssetList(br),
                });
            }

            if (version >= 3)
            {
                var mapCount = br.ReadInt32();
                if (mapCount < 0 || mapCount > 10_000)
                    return false;
                prebuiltMapIndices = new Dictionary<string, List<int>>(mapCount);
                for (var i = 0; i < mapCount; i++)
                {
                    var key = br.ReadString();
                    var n = br.ReadInt32();
                    if (n < 0 || n > count)
                        return false;
                    var idxs = new List<int>(n);
                    for (var j = 0; j < n; j++)
                        idxs.Add(br.ReadInt32());
                    prebuiltMapIndices[key] = idxs;
                }
            }

            entries = list;
            loadedVersion = version;
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[CharDB] Cache load failed, falling back to JSON: {ex.Message}");
            entries = null;
            prebuiltMapIndices = null;
            loadedVersion = 0;
            return false;
        }
    }

    void TrySaveBinaryCache(string sourcePath, List<BundleEntry> entries, Dictionary<string, List<BundleEntry>> map)
    {
        try
        {
            if (entries == null) return;
            var cachePath = ResolveCachePath(sourcePath);
            var srcInfo = new FileInfo(sourcePath);
            var dir = Path.GetDirectoryName(cachePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            // Build entry index lookup for map serialization.
            var indexOf = new Dictionary<BundleEntry, int>(entries.Count);
            for (var i = 0; i < entries.Count; i++)
                indexOf[entries[i]] = i;

            var tmp = cachePath + ".tmp";
            using (var fs = File.Create(tmp))
            using (var bw = new BinaryWriter(fs, Encoding.UTF8))
            {
                bw.Write(CacheVersion);
                bw.Write(srcInfo.Length);
                bw.Write(srcInfo.LastWriteTimeUtc.Ticks);
                bw.Write(entries.Count);
                foreach (var entry in entries)
                {
                    bw.Write(entry?.file ?? "");
                    WriteStringList(bw, entry?.containers);
                    WriteAssetList(bw, entry?.assets);
                }

                var ordered = (map ?? new Dictionary<string, List<BundleEntry>>())
                    .OrderBy(kv => int.TryParse(kv.Key, out var n) ? n : int.MaxValue)
                    .ToList();
                bw.Write(ordered.Count);
                foreach (var kv in ordered)
                {
                    bw.Write(kv.Key ?? "");
                    var idxs = new List<int>();
                    if (kv.Value != null)
                    {
                        foreach (var e in kv.Value)
                        {
                            if (e != null && indexOf.TryGetValue(e, out var idx))
                                idxs.Add(idx);
                        }
                    }
                    bw.Write(idxs.Count);
                    foreach (var idx in idxs)
                        bw.Write(idx);
                }
            }

            if (File.Exists(cachePath))
                File.Delete(cachePath);
            File.Move(tmp, cachePath);
            Debug.Log($"[CharDB] Wrote binary index cache v{CacheVersion}: {cachePath} ({new FileInfo(cachePath).Length / (1024 * 1024.0):0.0} MB, {entries.Count} entries)");
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[CharDB] Cache save failed: {ex.Message}");
        }
    }

    static List<string> ReadStringList(BinaryReader br)
    {
        var n = br.ReadInt32();
        var list = new List<string>(Math.Max(0, n));
        for (var i = 0; i < n; i++)
            list.Add(br.ReadString());
        return list;
    }

    static void WriteStringList(BinaryWriter bw, List<string> list)
    {
        if (list == null)
        {
            bw.Write(0);
            return;
        }
        bw.Write(list.Count);
        foreach (var s in list)
            bw.Write(s ?? "");
    }

    static List<AssetInfo> ReadAssetList(BinaryReader br)
    {
        var n = br.ReadInt32();
        var list = new List<AssetInfo>(Math.Max(0, n));
        for (var i = 0; i < n; i++)
        {
            list.Add(new AssetInfo
            {
                name = br.ReadString(),
                type = br.ReadString(),
            });
        }
        return list;
    }

    static void WriteAssetList(BinaryWriter bw, List<AssetInfo> list)
    {
        if (list == null)
        {
            bw.Write(0);
            return;
        }
        bw.Write(list.Count);
        foreach (var a in list)
        {
            bw.Write(a?.name ?? "");
            bw.Write(a?.type ?? "");
        }
    }

    static List<BundleEntry> FilterViewerRelevantEntries(List<BundleEntry> source)
    {
        if (source == null || source.Count == 0)
            return source ?? new List<BundleEntry>();

        var kept = new List<BundleEntry>(Math.Min(source.Count, 60000));
        foreach (var entry in source)
        {
            if (IsViewerRelevantEntry(entry))
                kept.Add(entry);
        }
        return kept;
    }

    static bool IsViewerRelevantEntry(BundleEntry entry)
    {
        if (entry == null) return false;

        // Animation clips are always useful for the anim browser / live catalog.
        if (entry.assets != null)
        {
            for (var i = 0; i < entry.assets.Count; i++)
            {
                var a = entry.assets[i];
                if (a == null) continue;
                if (string.Equals(a.type, "AnimationClip", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.type, "AnimatorController", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(a.type, "Avatar", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        foreach (var name in EnumerateEntryNames(entry))
        {
            if (string.IsNullOrEmpty(name)) continue;
            var lower = name.ToLowerInvariant();

            // Character model / accessory prefabs
            if (lower.Contains("m_dress_") || lower.Contains("m_hair_") ||
                lower.Contains("m_head_") || lower.Contains("m_acce_") ||
                lower.StartsWith("chr_") || lower.Contains("/chr_") || lower.Contains("\\chr_"))
                return true;

            // Root motion / motion assets
            if (lower.Contains(".anim") || lower.Contains("_root") || lower.Contains("mot_"))
                return true;

            // Scene / live stage assets used by the viewer
            if (lower.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                return true;

            var baseName = Path.GetFileNameWithoutExtension(lower);
            if (string.IsNullOrEmpty(baseName))
                baseName = lower;

            if (baseName.StartsWith("stage_") ||
                baseName.StartsWith("bgmodel_") ||
                baseName.StartsWith("home_") ||
                baseName.StartsWith("adv_still_") ||
                baseName.StartsWith("cut_s") ||
                baseName.StartsWith("cut_") ||
                baseName.StartsWith("mvscene") ||
                baseName.StartsWith("auditionstage_") ||
                baseName.StartsWith("challengetour_ingamestage_"))
                return true;

            if (Regex.IsMatch(baseName, @"^s\d{2}_\d{8}_\d{2}") ||
                Regex.IsMatch(baseName, @"^\d{3}_[a-z0-9]+$"))
                return true;

            if (lower.Contains("monitor_movie") || lower.Contains("monitor_live") ||
                lower.Contains("crimana") || lower.Contains("livecamera") ||
                lower.Contains("livestage") || lower.Contains("playabledirector"))
                return true;
        }

        return false;
    }

    internal static bool IsValidCharId(string id)
    {
        if (string.IsNullOrEmpty(id) || !id.All(char.IsDigit)) return false;
        if (!int.TryParse(id, out var n)) return false;
        return (n >= 1 && n <= 28) || (n >= 83 && n <= 91);
    }

    private static readonly string[] NonCharacterKeywords =
        { "gasha", "effectscene", "effect_scene", "bonuscard", "homescreen", "lobby" };

    private static bool IsNonCharacterEntry(BundleEntry entry)
    {
        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
            {
                if (string.IsNullOrEmpty(c)) continue;
                var lower = c.ToLowerInvariant();
                foreach (var kw in NonCharacterKeywords)
                    if (lower.Contains(kw)) return true;
            }
        }
        if (entry.assets != null)
        {
            foreach (var a in entry.assets)
            {
                if (a == null || string.IsNullOrEmpty(a.name)) continue;
                var lower = a.name.ToLowerInvariant();
                foreach (var kw in NonCharacterKeywords)
                    if (lower.Contains(kw)) return true;
            }
        }
        return false;
    }

    Dictionary<string, List<BundleEntry>> BuildCharacterMapFromEntries(List<BundleEntry> entries)
    {
        var map = new Dictionary<string, List<BundleEntry>>();
        if (entries == null) return map;

        foreach (var entry in entries)
        {
            if (entry == null || IsNonCharacterEntry(entry)) continue;
            var cid = ExtractCharIdFromEntry(entry);
            if (cid == null || !IsValidCharId(cid)) continue;
            if (!map.TryGetValue(cid, out var list))
            {
                list = new List<BundleEntry>();
                map[cid] = list;
            }
            list.Add(entry);
        }
        return map;
    }

    public List<BundleEntry> Query(string charId = null, string type = null, string keyword = null)
    {
        IEnumerable<BundleEntry> r = AllEntries;
        if (!string.IsNullOrEmpty(charId) && ByCharacter.TryGetValue(charId, out var ce)) r = ce;
        if (!string.IsNullOrEmpty(type))
            r = r.Where(e => e.assets != null && e.assets.Any(a =>
                a.type != null && a.type.IndexOf(type, StringComparison.OrdinalIgnoreCase) >= 0));
        if (!string.IsNullOrEmpty(keyword))
            r = r.Where(e =>
                (e.containers != null && e.containers.Any(c => c.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)) ||
                (e.assets != null && e.assets.Any(a => a.name != null && a.name.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0)));
        return r.ToList();
    }

    // A cutscene can contain referenced assets named m_head/m_hair without
    // being a character part. Only a loadable part prefab belongs in these lists.
    void ApplyVerifiedModelPartAdditions()
    {
        var path = PrismDataPaths.File("prism_model_part_additions.tsv");
        if (!File.Exists(path)) return;
        foreach (var row in File.ReadLines(path).Skip(1))
        {
            var cells = row.Split('\t');
            if (cells.Length < 4 || !int.TryParse(cells[0], out var id) || !IsValidCharId(cells[0]) ||
                cells[2] != $"m_head_{id:00}.prefab" || !cells[3].StartsWith("CAB-", StringComparison.Ordinal)) continue;
            var entry = AllEntries.FirstOrDefault(e => e.BundleName == cells[1]);
            if (entry == null)
            {
                entry = new BundleEntry { file = cells[1], containers = new List<string> { cells[2] } };
                AllEntries.Add(entry);
            }
            if (!ByCharacter.TryGetValue(cells[0], out var entries)) ByCharacter[cells[0]] = entries = new List<BundleEntry>();
            if (!entries.Contains(entry)) entries.Add(entry);
        }
    }

    List<BundleEntry> GetModelParts(string charId, string prefix) =>
        Query(charId, keyword: prefix).Where(e => e.containers != null && e.containers.Any(path =>
            path != null && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(path.Replace('\\', '/')).StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase))).ToList();

    public List<BundleEntry> GetDresses(string charId) => GetModelParts(charId, "m_dress");
    public List<BundleEntry> GetHairs(string charId) => GetModelParts(charId, "m_hair");
    public List<BundleEntry> GetHeads(string charId) => GetModelParts(charId, "m_head");
    public List<BundleEntry> GetAccessories(string charId) => GetModelParts(charId, "m_acce");
    public List<BundleEntry> GetAnimations(string charId) =>
        Query(charId, type: "AnimationClip");

    public List<BundleEntry> GetGameScenes()
    {
        if (_cachedGameScenes != null)
            return _cachedGameScenes;
        _cachedGameScenes = AllEntries.Where(IsGameSceneEntry).ToList();
        return _cachedGameScenes;
    }

    public string GetRootAssetName(BundleEntry entry)
    {
        if (entry.containers != null && entry.containers.Count > 0)
            return entry.containers[0].Replace(".prefab", "").Replace(".fbx", "");
        var go = entry.assets?.FirstOrDefault(a => a.type == "AssetBundle");
        if (go != null) return go.name.Replace(".prefab", "").Replace(".fbx", "");
        return null;
    }

    public static string GetSceneCategory(BundleEntry entry)
    {
        var name = GetPrimarySceneAssetName(entry);
        if (string.IsNullOrEmpty(name)) return "Other";

        var lower = Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
        if (lower.StartsWith("stage_")) return "Stage";
        if (IsLiveSceneName(lower) || HasLiveSceneMarkers(entry)) return "Live";
        if (lower.StartsWith("bgmodel_")) return "BG";
        if (lower.StartsWith("home_")) return "Home";
        if (lower.StartsWith("adv_still_")) return "Still";
        if (lower.StartsWith("cut_s") || lower.StartsWith("cut_")) return "Cut";
        if (Regex.IsMatch(lower, @"^s\d{2}_\d{8}_\d{2}")) return "Story";
        return "Other";
    }

    public static bool MatchesSceneCategory(BundleEntry entry, string filter)
    {
        if (filter == "All") return true;
        if (filter == "Movie") return HasVideoSceneMarkers(entry);
        var category = GetSceneCategory(entry);
        return category == filter || (filter == "Live" && category == "Stage");
    }

    public static bool IsGameSceneEntry(BundleEntry entry)
    {
        // Names such as BgModel_*.png / *.mat describe scene dependencies,
        // not independently loadable scene roots.
        var name = GetSceneContainerPath(entry);
        if (string.IsNullOrEmpty(name)) return false;

        var lower = Path.GetFileNameWithoutExtension(name).ToLowerInvariant();
        if (lower.StartsWith("m_") || lower.StartsWith("chr_") || lower.StartsWith("sd_"))
            return false;

        if (HasLiveSceneMarkers(entry))
            return true;

        if (IsLiveSceneName(lower) ||
            lower.StartsWith("bgmodel_") ||
            lower.StartsWith("stage_") ||
            lower.StartsWith("home_") ||
            lower.StartsWith("adv_still_") ||
            lower.StartsWith("cut_s") ||
            lower.StartsWith("cut_"))
            return true;

        return Regex.IsMatch(lower, @"^s\d{2}_\d{8}_\d{2}$");
    }

    public static string GetSceneContainerPath(BundleEntry entry)
    {
        if (entry == null) return null;
        string prefab = null;
        if (entry.containers != null)
            foreach (var path in entry.containers)
            {
                if (string.IsNullOrEmpty(path)) continue;
                if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)) return path;
                if (prefab == null && path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) prefab = path;
            }
        if (prefab != null) return prefab;
        // Some older index entries retain the root only as AssetBundle.name.
        // Never accept a texture/material/GameObject display name as a path.
        if (entry.assets != null)
            foreach (var asset in entry.assets)
            {
                if (asset == null || string.IsNullOrEmpty(asset.name) ||
                    !string.Equals(asset.type, "AssetBundle", StringComparison.OrdinalIgnoreCase)) continue;
                if (asset.name.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)) return asset.name;
                if (prefab == null && asset.name.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) prefab = asset.name;
            }
        return prefab;
    }

    private static bool IsLiveSceneName(string lower)
    {
        if (string.IsNullOrEmpty(lower)) return false;
        return lower.StartsWith("stage_") ||
               lower.StartsWith("mvscene") ||
               lower.StartsWith("auditionstage_") ||
               lower.StartsWith("challengetour_ingamestage_") ||
               Regex.IsMatch(lower, @"^\d{3}_[a-z0-9]+$");
    }

    /// <summary>
    /// True when the entry looks like a CRI/movie monitor stage (not just a regular live stage).
    /// Used by ViewerUI Movie tab and CharacterLoader movie midframe preview fallback.
    /// </summary>
    public static bool HasVideoSceneMarkers(BundleEntry entry)
    {
        if (entry == null) return false;
        foreach (var name in EnumerateEntryNames(entry))
        {
            if (string.IsNullOrEmpty(name)) continue;
            var lower = name.ToLowerInvariant();
            if (lower.Contains("monitor_movie") ||
                lower.Contains("monitor_live") ||
                lower.Contains("crimana") ||
                lower.Contains("criware") ||
                lower.Contains("movie") ||
                lower.Contains("usm") ||
                lower.Contains("sofdec") ||
                lower.Contains("mana"))
                return true;
        }
        if (entry.assets != null)
        {
            foreach (var a in entry.assets)
            {
                if (a == null) continue;
                var t = (a.type ?? "").ToLowerInvariant();
                var n = (a.name ?? "").ToLowerInvariant();
                if (t.Contains("movie") || t.Contains("video") || t.Contains("cri") ||
                    n.Contains("movie") || n.Contains("monitor_movie") || n.Contains("crimana"))
                    return true;
            }
        }
        return false;
    }

    private static bool HasLiveSceneMarkers(BundleEntry entry)
    {
        if (entry == null) return false;
        foreach (var name in EnumerateEntryNames(entry))
        {
            var lower = name.ToLowerInvariant();
            if (lower.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) ||
                lower.Contains("monitor_movie") ||
                lower.Contains("monitor_live") ||
                lower.Contains("crimana") ||
                lower.Contains("livecamera") ||
                lower.Contains("livestage") ||
                lower.Contains("playabledirector"))
                return true;
        }
        return false;
    }

    private static string GetPrimarySceneAssetName(BundleEntry entry)
    {
        if (entry == null) return null;
        var root = GetSceneContainerPath(entry);
        if (root != null) return root;
        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
            {
                if (!string.IsNullOrEmpty(c))
                    return c;
            }
        }
        if (entry.assets != null)
        {
            foreach (var a in entry.assets)
            {
                if (a != null && !string.IsNullOrEmpty(a.name))
                    return a.name;
            }
        }
        return entry.file;
    }

    private static IEnumerable<string> EnumerateEntryNames(BundleEntry entry)
    {
        if (entry == null) yield break;
        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
                if (!string.IsNullOrEmpty(c)) yield return c;
        }
        if (entry.assets != null)
        {
            foreach (var a in entry.assets)
                if (a != null && !string.IsNullOrEmpty(a.name)) yield return a.name;
        }
        if (!string.IsNullOrEmpty(entry.file))
            yield return entry.file;
    }

    public static string ExtractCharIdFromEntry(BundleEntry entry)
    {
        var allNames = new List<string>();
        if (entry.containers != null) allNames.AddRange(entry.containers);
        if (entry.assets != null)
        {
            foreach (var a in entry.assets)
                if (!string.IsNullOrEmpty(a.name)) allNames.Add(a.name);
        }

        foreach (var s in allNames)
        {
            var id = ExtractCharIdMPrefix(s);
            if (id != null) return id;
        }
        foreach (var s in allNames)
        {
            var id = ExtractCharIdAnimationName(s);
            if (id != null) return id;
        }
        foreach (var s in allNames)
        {
            var id = ExtractCharIdChr(s);
            if (id != null) return id;
        }
        return null;
    }

    private static string ExtractCharIdAnimationName(string s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        var m = Regex.Match(s, @"(?:^|_)(\d{2})[a-zA-Z]", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var candidate = m.Groups[1].Value.TrimStart('0');
            if (string.IsNullOrEmpty(candidate)) candidate = "0";
            if (candidate.All(char.IsDigit) && IsValidCharId(candidate))
                return candidate;
            if (IsValidCharId(m.Groups[1].Value))
                return int.Parse(m.Groups[1].Value).ToString();
        }
        m = Regex.Match(s, @"_(\d{2})(?:_|\.|$)", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var candidate = m.Groups[1].Value.TrimStart('0');
            if (string.IsNullOrEmpty(candidate)) candidate = "0";
            if (IsValidCharId(candidate))
                return candidate;
        }
        return null;
    }

    private static string ExtractCharIdMPrefix(string s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        var lower = s.ToLowerInvariant();
        var m = Regex.Match(lower, @"m_(?:dress|hair|head)_\d{4}_(\d{2})[a-z]");
        if (m.Success)
        {
            var id = m.Groups[1].Value.TrimStart('0');
            if (string.IsNullOrEmpty(id)) id = "0";
            if (IsValidCharId(id)) return id;
        }
        m = Regex.Match(lower, @"m_acce_.*_(\d{2})(?:_|\.|$)");
        if (m.Success)
        {
            var id = m.Groups[1].Value.TrimStart('0');
            if (string.IsNullOrEmpty(id)) id = "0";
            if (IsValidCharId(id)) return id;
        }
        return null;
    }

    private static string ExtractCharIdChr(string s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        var lower = s.ToLowerInvariant();
        if (lower.StartsWith("chr_") && lower.Length >= 7)
        {
            var two = lower.Substring(5, 2);
            if (two.All(char.IsDigit))
            {
                var id = two.TrimStart('0');
                if (string.IsNullOrEmpty(id)) id = "0";
                if (IsValidCharId(id)) return id;
            }
        }
        return null;
    }

    public static string CharIdToName(string id) => id switch
    {
        "1" => "Mano Sakuragi",
        "2" => "Hiori Kazano",
        "3" => "Meguru Hachimiya",
        "4" => "Kogane Tsukioka",
        "5" => "Mamimi Tanaka",
        "6" => "Sakuya Shirase",
        "7" => "Yuika Mitsumine",
        "8" => "Kiriko Yukoku",
        "9" => "Kaho Komiya",
        "10" => "Chiyoko Sonoda",
        "11" => "Juri Saijo",
        "12" => "Rinze Morino",
        "13" => "Natsuha Arisugawa",
        "14" => "Amana Osaki",
        "15" => "Tenka Osaki",
        "16" => "Chiyuki Kuwayama",
        "17" => "Asahi Serizawa",
        "18" => "Fuyuko Mayuzumi",
        "19" => "Mei Izumi",
        "20" => "Toru Asakura",
        "21" => "Madoka Higuchi",
        "22" => "Koito Fukumaru",
        "23" => "Hinana Ichikawa",
        "24" => "Nichika Nanakusa",
        "25" => "Mikoto Aketa",
        "26" => "Luca Ikaruga",
        "27" => "Hana Suzuki",
        "28" => "Haruki Ikuta",
        // IDs/names verified against prism_character_body_params.tsv (game master).
        "83" => "Iori Minase",
        "84" => "Yayoi Takatsuki",
        "85" => "Miki Hoshii",
        "86" => "Chihaya Kisaragi",
        "87" => "Takane Shijo",
        "88" => "Makoto Kikuchi",
        "89" => "Haruka Amami",
        "90" => "Hazuki Nanakusa",
        "91" => "Producer",
        _ => $"Char_{id}"
    };

    sealed class LoadResult
    {
        public List<BundleEntry> entries;
        public Dictionary<string, List<BundleEntry>> byCharacter;
        public bool loadedFromCache;
        public int cacheVersion;
        public int droppedBySlim;
        public bool needsCacheRewrite;
        public string sourcePath;
    }

    [Serializable] public class IndexWrapper { public List<BundleEntry> entries; }

    [Serializable]
    public class BundleEntry
    {
        public string file;
        public List<AssetInfo> assets = new();
        public List<string> containers = new();
        public string BundleName => file;
    }

    [Serializable]
    public class AssetInfo
    {
        public string name;
        public string type;
    }
}
