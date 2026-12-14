using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.SceneManagement;

public enum PrismSceneLoadState { Idle, Loading, Loaded, Preview, ControlsOnly, Blocked, Failed }

public sealed partial class CharacterLoader
{
    Coroutine _sceneSelectionCoroutine;
    PrismCoroutineBatch _sceneSelectionBatch;
    AsyncOperation _activeSceneOperation;
    Scene _pendingAssemblySource;
    GameObject _pendingSceneInstance;
    int _sceneSelectionGeneration;
    Texture2D _movieScenePreviewTexture;
    Material _movieScenePreviewMaterial;
    GameObject _characterHiddenForSceneModel;
    public PrismSceneLoadState SceneLoadState { get; private set; }
    public string SceneLoadMessage { get; private set; } = "请选择预制体场景；标为「3D受限」的 Unity 场景暂不直接显示。";
    public bool IsSceneLoadPending => _sceneSelectionBatch != null || (_activeSceneOperation != null && !_activeSceneOperation.isDone);
    public string CurrentSceneBundleName => _sceneInstance != null ? _currentSceneEntry?.BundleName : null;
    internal bool IsSceneModelPreview { get; private set; }
    internal Material SceneSkyboxMaterial { get; private set; }
    PrismMvStageCamera _originalStageCamera;
    internal PrismMvStageCamera ActiveOriginalStageCamera { get; private set; }
    internal bool CanUseSosStageCamera => _bodyInstance != null && _headInstance != null;

    public static string SceneLoadModeLabel(CharacterDatabase.BundleEntry entry)
    {
        var path = CharacterDatabase.GetSceneContainerPath(entry);
        if (path == null) return "非场景";
        if (!path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)) return "预制体";
        if (entry.BundleName == PrismMvStageCamera.SosBundle && PrismAssembledStage.Matches(entry))
            return "MV 舞台 / 静态机位";
        if (PrismStageVideoCatalog.Find(entry.BundleName)?.Available == true && PrismAssembledStage.Matches(entry))
            return "MV 舞台 / 台屏视频";
        if (!AllowHeavyUnitySceneLoads)
            return CharacterDatabase.HasVideoSceneMarkers(entry) ? "视频截图 / 3D受限" : "3D受限";
        return ShouldUseLightweightUnitySceneLoad(entry) ? "控制数据（非3D预览）" : "Unity场景";
    }

    void SceneSelectionFailed(string reason, bool blocked = false)
    {
        SceneLoadState = blocked ? PrismSceneLoadState.Blocked : PrismSceneLoadState.Failed;
        SceneLoadMessage = reason + (_sceneInstance != null ? "；保留原场景。" : "。");
        Debug.LogWarning("[SceneSelection] " + SceneLoadMessage);
    }

    internal void LoadAssembledScene(PrismAssembledStage.Record record)
    {
        if (record?.Available != true) return;
        BeginSceneSelection(record.Entry, record.IsUnity);
    }

    internal void LoadSceneModel(CharacterDatabase.BundleEntry entry)
    {
        var stage = PrismAssembledStage.Find(entry);
        BeginSceneSelection(entry, stageSubtree: stage is { Available: true, IsUnity: true }, modelOnly: true);
    }

    internal void ToggleSosStageCamera()
    {
        if (IsSceneLoadPending || IsSosOpeningPending) return;
        if (ActiveOriginalStageCamera != null)
        {
            ExitOriginalStageCamera();
            return;
        }
        if (!CanUseSosStageCamera) return;
        if (_originalStageCamera != null)
        {
            ActiveOriginalStageCamera = _originalStageCamera;
            return;
        }
        var record = Array.Find(PrismAssembledStage.Catalog, item => item.Bundle == PrismMvStageCamera.SosBundle);
        if (record?.Available != true)
        {
            SceneSelectionFailed("《SOS》原版场景未通过资源校验");
            return;
        }
        BeginSceneSelection(record.Entry, stageSubtree: true, startOriginalCamera: true);
    }

    internal void ExitOriginalStageCamera()
    {
        EndSosOpening();
        if (ActiveOriginalStageCamera == null) return;
        ActiveOriginalStageCamera = null;
        Camera.main?.GetComponent<OrbitCamera>()?.ReleaseOriginalStageCamera();
    }

    void BeginSceneSelection(CharacterDatabase.BundleEntry entry, bool stageSubtree = false, bool startOriginalCamera = false,
        bool modelOnly = false)
    {
        if (IsSceneLoadPending) return;
        if (!CharacterDatabase.IsGameSceneEntry(entry))
        {
            SceneSelectionFailed("所选资源不是可加载的场景预制体或 Unity 场景");
            return;
        }
        var path = CharacterDatabase.GetSceneContainerPath(entry);
        stageSubtree |= !modelOnly && (entry.BundleName == PrismMvStageCamera.SosBundle ||
            PrismStageVideoCatalog.Find(entry.BundleName)?.Available == true) && PrismAssembledStage.Matches(entry);
        var title = Path.GetFileName(path);
        if (_sceneInstance != null && IsSceneModelPreview == modelOnly &&
            string.Equals(CurrentSceneBundleName, entry.BundleName, StringComparison.OrdinalIgnoreCase))
        {
            SceneLoadState = _movieScenePreviewTexture != null ? PrismSceneLoadState.Preview :
                _hasLoadedUnityScene && ShouldUseLightweightUnitySceneLoad(entry) ? PrismSceneLoadState.ControlsOnly : PrismSceneLoadState.Loaded;
            SceneLoadMessage = "当前已加载：" + title;
            return;
        }
        if (modelOnly && !stageSubtree && !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
        {
            SceneSelectionFailed("没有已核实的模型：" + title);
            return;
        }
        if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase) && !AllowHeavyUnitySceneLoads && !stageSubtree)
        {
            if (CharacterDatabase.HasVideoSceneMarkers(entry))
            {
                try
                {
                    if (TryLoadMovieScenePreview(entry))
                    {
                        SceneLoadState = PrismSceneLoadState.Preview;
                        SceneLoadMessage = "已显示视频截图（不是3D场景）：" + title;
                        return;
                    }
                }
                catch (Exception ex) { Debug.LogWarning("[SceneSelection] Movie preview: " + ex.Message); }
            }
            SceneSelectionFailed("3D受限：" + title + " 依赖游戏场景运行时，防卡死保护未开放直接加载；不是加载成功", true);
            return;
        }
        if (BundleManager.Instance == null)
        {
            SceneSelectionFailed("资源管理器尚未准备好");
            return;
        }
        SceneLoadState = PrismSceneLoadState.Loading;
        SceneLoadMessage = "正在读取场景及依赖：" + title;
        var generation = ++_sceneSelectionGeneration;
        var batch = new PrismCoroutineBatch(new[] { PrepareSceneSelection(entry, path, stageSubtree, startOriginalCamera, modelOnly) }, concurrency: 1);
        _sceneSelectionBatch = batch;
        _sceneSelectionCoroutine = StartCoroutine(RunSceneSelection(batch, generation));
    }

    IEnumerator RunSceneSelection(PrismCoroutineBatch batch, int generation)
    {
        // Paint the loading state before starting any Unity asset work.
        yield return null;
        yield return batch.Run();
        if (generation != _sceneSelectionGeneration) yield break;
        if (batch.Error != null) SceneSelectionFailed("场景加载失败：" + batch.Error.Message);
        else if (SceneLoadState == PrismSceneLoadState.Loading) SceneSelectionFailed("场景加载失败，资源或依赖未能解析");
        batch.Dispose();
        _sceneSelectionBatch = null;
        _sceneSelectionCoroutine = null;
    }

    IEnumerator PrepareSceneSelection(CharacterDatabase.BundleEntry entry, string path, bool stageSubtree, bool startOriginalCamera,
        bool modelOnly)
    {
        if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
        {
            if (stageSubtree && PrismAssembledStage.Find(entry) is { Available: true, IsUnity: true } stage)
            {
                yield return LoadAssembledUnityStage(entry, stage, startOriginalCamera, modelOnly);
                yield break;
            }
            yield return LoadUnityScene(entry);
            if (_sceneInstance != null && _currentSceneEntry == entry)
            {
                var controls = ShouldUseLightweightUnitySceneLoad(entry);
                SceneLoadState = controls ? PrismSceneLoadState.ControlsOnly : PrismSceneLoadState.Loaded;
                SceneLoadMessage = (controls ? "已加载控制数据，不显示场景网格：" : "已加载：") + Path.GetFileName(path);
            }
            yield break;
        }
        // Retain support for older indexes with only AssetBundle.name recorded.
        var prefabEntry = entry;
        if (entry.containers == null || !entry.containers.Contains(path))
            prefabEntry = new CharacterDatabase.BundleEntry { file = entry.file, assets = entry.assets, containers = new List<string> { path } };
        GameObject prefab = null;
        yield return LoadPrefabAsync(prefabEntry, loaded => prefab = loaded);
        if (prefab == null)
        {
            SceneSelectionFailed("无法读取场景预制体，游戏资源或依赖可能未下载完整：" + Path.GetFileName(path));
            yield break;
        }
        SceneLoadMessage = "正在组装场景：" + Path.GetFileName(path);
        yield return null;
        CommitScenePrefab(prefab, entry, path, modelOnly: modelOnly);
    }

    IEnumerator LoadAssembledUnityStage(CharacterDatabase.BundleEntry entry, PrismAssembledStage.Record stage, bool startOriginalCamera,
        bool modelOnly)
    {
        var generation = _sceneSelectionGeneration;
        AssetBundle bundle = null;
        yield return BundleManager.Instance.LoadWithDepsAsync(stage.Bundle, b => bundle = b);
        if (bundle == null)
            throw new InvalidOperationException("本地 Unity 场景包缺失：" + stage.File);
        var paths = Array.FindAll(bundle.GetAllScenePaths(), p =>
            string.Equals(Path.GetFileName(p), stage.File, StringComparison.OrdinalIgnoreCase));
        if (paths.Length != 1)
            throw new InvalidOperationException("场景地址不唯一：" + stage.File);
        // The game's standalone bundles register bare names such as 140_poison
        // rather than project paths. Resolve it only after the exact bundle
        // address above was verified, and never select a scene already open.
        var sceneName = Path.GetFileNameWithoutExtension(paths[0]);
        if (SceneManager.GetSceneByName(sceneName).isLoaded)
            throw new InvalidOperationException("原场景已在使用：" + stage.File);

        var loaded = default(Scene);
        var originallyActiveRoots = new HashSet<GameObject>();
        void OnLoaded(Scene scene, LoadSceneMode mode)
        {
            if (!string.Equals(scene.name, sceneName, StringComparison.OrdinalIgnoreCase))
                return;
            SceneManager.sceneLoaded -= OnLoaded;
            foreach (var root in scene.GetRootGameObjects())
            {
                if (root.activeSelf) originallyActiveRoots.Add(root);
                root.SetActive(false);
            }
            // Unity cannot cancel an in-flight additive load. Reclaim it even
            // when ClearScene stopped the selection coroutine.
            if (generation != _sceneSelectionGeneration || this == null)
            {
                var cleanup = SceneManager.UnloadSceneAsync(scene);
                if (this != null) _activeSceneOperation = cleanup;
                return;
            }
            loaded = scene;
            _pendingAssemblySource = scene;
        }

        SceneManager.sceneLoaded += OnLoaded;
        AsyncOperation op;
        try { op = SceneManager.LoadSceneAsync(sceneName, LoadSceneMode.Additive); }
        catch { SceneManager.sceneLoaded -= OnLoaded; throw; }
        if (op == null)
        {
            SceneManager.sceneLoaded -= OnLoaded;
            throw new InvalidOperationException("Unity 无法打开原场景：" + stage.File);
        }
        _activeSceneOperation = op;
        yield return op;
        SceneManager.sceneLoaded -= OnLoaded;
        if (generation != _sceneSelectionGeneration) yield break;
        if (!loaded.IsValid() || !loaded.isLoaded)
            throw new InvalidOperationException("未取得原场景：" + stage.File);

        AsyncOperation unload = null;
        try
        {
            var nodes = stage.Root.Split('/');
            var roots = Array.FindAll(loaded.GetRootGameObjects(), obj => obj.name == nodes[0]);
            if (roots.Length != 1)
                throw new InvalidOperationException("原场景根节点不唯一：" + stage.Root);
            var child = roots[0].transform;
            for (var i = 1; i < nodes.Length; i++)
            {
                Transform match = null;
                foreach (Transform item in child)
                    if (item.name == nodes[i])
                    {
                        if (match != null) throw new InvalidOperationException("舞台节点不唯一：" + stage.Root);
                        match = item;
                    }
                child = match ?? throw new InvalidOperationException("找不到游戏原舞台节点：" + stage.Root);
            }
            if (modelOnly)
                CommitScenePrefab(child.gameObject, entry, stage.Root, child, modelOnly: true);
            else
            {
                var skybox = PrismStageSky.ReadSkybox(loaded);
                var skyGeometry = PrismStageSky.ReadExternalGeometry(stage.Bundle, loaded, originallyActiveRoots);
                var originalCamera = PrismMvStageCamera.Read(stage.Bundle, loaded, _soloLive?.bundle == stage.Bundle ? nodes[0] : null);
                var sosScreen = PrismSosStageScreen.Read(stage.Bundle, loaded, child);
                var externalScreens = PrismStageVideoCatalog.ReadExternalScreens(stage.Bundle, loaded);
                CommitScenePrefab(child.gameObject, entry, stage.Root, child, skybox, skyGeometry, originalCamera, sosScreen, externalScreens);
                if (startOriginalCamera && CanUseSosStageCamera)
                    ActiveOriginalStageCamera = originalCamera;
            }
        }
        finally
        {
            _pendingAssemblySource = default;
            unload = SceneManager.UnloadSceneAsync(loaded);
            _activeSceneOperation = unload;
        }
        if (unload != null) yield return unload;
    }

    void CommitScenePrefab(GameObject prefab, CharacterDatabase.BundleEntry entry, string path, Transform originalSceneTransform = null,
        Material skybox = null, PrismStageSky.Geometry[] skyGeometry = null, PrismMvStageCamera originalCamera = null,
        PrismSosStageScreen sosScreen = null, (Transform Source, string Name)[] externalScreens = null, bool modelOnly = false)
    {
        var committed = false;
        GameObject staging = null;
        try
        {
            if (modelOnly)
            {
                staging = new GameObject("SceneModelStaging");
                staging.SetActive(false);
            }
            _pendingSceneInstance = Instantiate(prefab, staging?.transform);
            var assembled = PrismAssembledStage.TryGet(entry, out var authoredMeshes);
            _pendingSceneInstance.name = assembled ? "Scene_" + prefab.name : "Scene";
            _pendingSceneInstance.SetActive(false);
            if (staging != null) _pendingSceneInstance.transform.SetParent(null, false);
            if (assembled)
            {
                if (originalSceneTransform != null)
                {
                    var matrix = originalSceneTransform.localToWorldMatrix;
                    var x = ((Vector3)matrix.GetColumn(0)).normalized;
                    var y = ((Vector3)matrix.GetColumn(1)).normalized;
                    var z = ((Vector3)matrix.GetColumn(2)).normalized;
                    if (Mathf.Abs(Vector3.Dot(x, y)) > .0001f || Mathf.Abs(Vector3.Dot(y, z)) > .0001f ||
                        Mathf.Abs(Vector3.Dot(x, z)) > .0001f)
                        throw new InvalidOperationException("原舞台带有剪切变换，无法按单一根节点预览：" + path);
                    _pendingSceneInstance.transform.SetPositionAndRotation(originalSceneTransform.position, originalSceneTransform.rotation);
                    _pendingSceneInstance.transform.localScale = originalSceneTransform.lossyScale;
                }
                PrismAssembledStage.CheckHierarchy(_pendingSceneInstance, entry.BundleName, authoredMeshes);
            }
            else
            {
                _pendingSceneInstance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
                _pendingSceneInstance.transform.localScale = Vector3.one;
            }
            if (modelOnly) PrepareStaticSceneModel(_pendingSceneInstance);
            if (!TryGetRendererBounds(new[] { _pendingSceneInstance }, out var bounds, out var count, out _, out var vertices, modelOnly) || vertices == 0)
                throw new InvalidOperationException("预制体不包含可预览的网格：" + Path.GetFileName(path));
            // Sky effects must not push the camera away from the stage.
            PrismStageSky.AddGeometry(_pendingSceneInstance.transform, skyGeometry);
            PrismStageVideoCatalog.AddExternalScreens(_pendingSceneInstance.transform, externalScreens);
            DisableSceneCamerasAndListeners(new[] { _pendingSceneInstance });
            DisableSceneRuntimeControllers(_pendingSceneInstance, modelOnly);
            ForceScenePreviewMaterials(_pendingSceneInstance);
            sosScreen?.Bind(_pendingSceneInstance);
            ClearSceneContent(keepModelCharacterHidden: modelOnly);
            _sceneInstance = _pendingSceneInstance; _pendingSceneInstance = null;
            _currentSceneEntry = entry; _sceneIndexOnlySelection = false;
            IsSceneModelPreview = modelOnly;
            SceneSkyboxMaterial = skybox;
            _originalStageCamera = originalCamera;
            _sosStageScreen = sosScreen;
            _sceneInstance.SetActive(true);
            if (modelOnly) HideCharacterForSceneModel();
            committed = true;
            SceneLoadState = PrismSceneLoadState.Loaded;
            var content = modelOnly ? "模型" : assembled ? "整场舞台" : "";
            SceneLoadMessage = $"已加载{content}：{(modelOnly ? prefab.name : Path.GetFileName(path))} · {count} 个渲染器";
            if (!modelOnly) AttachSceneLighting(bounds);
            // Independent scene browsing also works before choosing a character.
            try
            {
                if (modelOnly || _bodyInstance == null && _headInstance == null)
                {
                    var orbit = Camera.main?.GetComponent<OrbitCamera>();
                    if (orbit != null) orbit.FocusBounds(bounds);
                }
            }
            catch (Exception ex) { Debug.LogWarning("[SceneSelection] Scene ready; camera framing warning: " + ex.Message); }
            Debug.Log($"[SceneSelection] Loaded prefab={path} renderers={count} vertices={vertices}");
        }
        finally
        {
            if (!committed) DestroyPendingScene();
            if (staging != null) Destroy(staging);
        }
    }

    static void PrepareStaticSceneModel(GameObject model)
    {
        foreach (var renderer in model.GetComponentsInChildren<Renderer>(true))
            if (!HasSceneMesh(renderer)) renderer.enabled = false;
        foreach (var collider in model.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
        foreach (var body in model.GetComponentsInChildren<Rigidbody>(true)) body.isKinematic = true;
        foreach (var cloth in model.GetComponentsInChildren<Cloth>(true)) cloth.enabled = false;
        foreach (var particles in model.GetComponentsInChildren<ParticleSystem>(true))
        {
            var main = particles.main;
            main.playOnAwake = false;
        }
    }

    static bool HasSceneMesh(Renderer renderer) => renderer is SkinnedMeshRenderer skin ? skin.sharedMesh != null :
        renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null;

    void HideCharacterForSceneModel()
    {
        if (_modelRoot == null || !_modelRoot.activeSelf) return;
        _characterHiddenForSceneModel = _modelRoot;
        _modelRoot.SetActive(false);
        RecoveredPrismRendererFeature.InvalidateDrawList();
    }

    void RestoreCharacterAfterSceneModel()
    {
        if (_characterHiddenForSceneModel != null)
        {
            _characterHiddenForSceneModel.SetActive(true);
            FrameModelForViewer("exit scene model");
            RecoveredPrismRendererFeature.InvalidateDrawList();
        }
        _characterHiddenForSceneModel = null;
    }

    void DestroyPendingScene()
    {
        if (_pendingSceneInstance == null) return;
        _pendingSceneInstance.SetActive(false); Destroy(_pendingSceneInstance); _pendingSceneInstance = null;
    }

    void CancelSceneSelection()
    {
        if (IsSosOpeningPending) EndSosOpening();
        ++_sceneSelectionGeneration;
        if (_sceneSelectionCoroutine != null) StopCoroutine(_sceneSelectionCoroutine);
        _sceneSelectionCoroutine = null;
        _sceneSelectionBatch?.Dispose(); _sceneSelectionBatch = null;
        if (_pendingAssemblySource.IsValid() && _pendingAssemblySource.isLoaded)
            _activeSceneOperation = SceneManager.UnloadSceneAsync(_pendingAssemblySource);
        _pendingAssemblySource = default;
        DestroyPendingScene();
    }
}
