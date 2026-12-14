using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Collections;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Timeline;

public sealed partial class CharacterLoader : MonoBehaviour
{
    private const string GameHumanoidAvatarBundle = "E5GFYKJQRKVYDZE7DCWSCUTHBU";
    private const string GameHumanoidAvatarName = "New_animAvatar";
    private static readonly bool EnableRuntimeHumanoidAvatarBuild = true;
    public static bool UseOriginalGameShaders { get; private set; }
    /// <summary>Player/game-restore default: turn original Anim2D3D path on before first load.</summary>
    public static void EnableOriginalGameShadersDefault()
    {
        UseOriginalGameShaders = true;
        UseOriginalBodyShaders = true;
        UseOriginalHeadShaders = true;
        UseOriginalHairShaders = true;
        UseOriginalAccessoryShaders = true;
        // Recovered EyeBall bytecode is stripped-white; keep Prism/EyeBall bridge.
        UseOriginalHeadEyeShaders = false;
        UseOriginalHeadBrowShaders = true;
        UseOriginalHeadFaceShaders = true;
        UseOriginalHeadMaskShaders = true;
        RecoveredPrismShaderGlobals.Initialize();
        RecoveredPrismOriginalShaders.Preload();
        Debug.Log("[CharLoader] Original game shaders enabled by default (body/head/hair/acce; eyes=Prism bridge)");
    }

    public static bool UseOriginalBodyShaders { get; private set; }
    public static bool UseOriginalHeadShaders { get; private set; }
    public static bool UseOriginalHeadEyeShaders { get; private set; }
    public static bool UseOriginalHeadBrowShaders { get; private set; }
    public static bool UseOriginalHeadFaceShaders { get; private set; }
    public static bool UseOriginalHeadMaskShaders { get; private set; }
    public static bool UseOriginalHairShaders { get; private set; }
    public static bool UseOriginalAccessoryShaders { get; private set; }
    public static CharacterLoader Instance { get; private set; }
    private Material _fallbackMat;

    // Model root 闂?the persistent top-level object
    private GameObject _modelRoot;
    // The skeleton hierarchy (from body prefab)
    private Transform _skeletonRoot;
    // Currently loaded avatar (from body bundle)
    private Avatar _avatar;
    // Bone name 闂?Transform lookup (rebuilt on body load)
    private readonly Dictionary<string, Transform> _boneMap = new();
    // SMR 闂?bone name snapshot (survives body destruction, used for rebinding)
    private readonly Dictionary<SkinnedMeshRenderer, (string[] boneNames, string rootBoneName)> _partBoneSnapshots = new();
    private readonly Dictionary<string, string> _catalogCandidateLogCache = new();
    private Dictionary<string, string> _catalogAssetHashCache = new();
    private Dictionary<string, List<CatalogAssetEntry>> _catalogAssetsByHashCache = new();
    private readonly Dictionary<string, Texture> _catalogTextureCache = new();
    private readonly Dictionary<string, Material> _catalogMaterialCache = new();
    private readonly Dictionary<string, Material> _materialMigrationCache = new(System.StringComparer.Ordinal);
    private readonly Dictionary<string, GameObject> _accessoryInstances = new();
    private readonly Dictionary<string, CharacterDatabase.BundleEntry> _accessoryEntries = new();
    // The game detaches only an accessory prefab's "acce" skeleton root and
    // parents that transform under the assembled body Head.  Keep ownership
    // here because the detached bone is no longer destroyed with the prefab
    // geometry root.
    private readonly Dictionary<GameObject, Transform> _detachedAccessoryBoneRoots = new();
    private readonly Dictionary<GameObject, (Vector3 position, Quaternion rotation, Vector3 scale)> _accessoryHeadRest = new();
    private Matrix4x4 _bodyHeadRestModelToLocal;
    private bool _hasBodyHeadRest;
    private readonly Dictionary<string, Material> _characterOriginalMaterials = new();
    private readonly Dictionary<string, (GameObject Prefab, LinkedListNode<string> Usage)> _prefabCache =
        new(System.StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _prefabCacheOrder = new();
    private const int PrefabCacheMax = 48;
    private readonly List<Transform> _hairAcceHelperRoots = new();

    // Currently loaded part instances
    private GameObject _bodyInstance, _headInstance, _hairInstance, _sceneInstance;
    private Transform _reparentedFaceBoneRoot;
    private Transform _reparentedFaceBoneOriginalParent;
    private Vector3 _reparentedFaceBoneRestLocalPosition;
    private Quaternion _reparentedFaceBoneRestLocalRotation = Quaternion.identity;
    private Vector3 _reparentedFaceBoneRestLocalScale = Vector3.one;
    private bool _hasReparentedFaceBoneRestLocal;
    private Vector3 _reparentedFaceGroupRestLocalPosition;
    private Quaternion _reparentedFaceGroupRestLocalRotation = Quaternion.identity;
    private Vector3 _reparentedFaceGroupRestLocalScale = Vector3.one;
    private bool _hasReparentedFaceGroupRestLocal;
    private string _currentCharacterId;
    public string CurrentCharacterId => _currentCharacterId;
    public GameObject CurrentHead => _headInstance;
    public GameObject CurrentHair => _hairInstance;
    public Animator CurrentFaceAnimator => FindFaceAnimator(_headInstance);
    public PrismFacialController CurrentFacialController =>
        _modelRoot != null ? _modelRoot.GetComponent<PrismFacialController>() : null;
    private string _currentBodyPrefabKey, _currentHeadPrefabKey, _currentHairPrefabKey;
    private string _currentBodyDressId;
    private string _lastPhysicsRebuildKey;
    private Scene _loadedUnityScene;
    private CharacterDatabase.BundleEntry _currentSceneEntry;
    private bool _hasLoadedUnityScene;
    private bool _sceneIndexOnlySelection;
    private bool _bodyVisible = true, _headVisible = true, _hairVisible = true, _accessoryVisible = true;
    // Unlike the base face, the optional blush is authored with its renderer
    // disabled. Keep its prefab state across the viewer's visibility resets.
    private readonly Dictionary<Renderer, bool> _headBlushRenderers = new Dictionary<Renderer, bool>();
    // Costume paint is separate from optional head blush. In particular Toru's
    // 20DRDS prefab includes an enabled grey penki texture; it is not a shadow.
    private readonly Dictionary<Renderer, bool> _costumeFacePaintRenderers = new();
    private readonly HashSet<PrismFaceOptionFollower> _costumeFacePaintFollowers = new();
    private bool _costumeFacePaintVisible = true;
    // Track the bundles for T-pose sampling
    private AssetBundle _bodyBundle;
    private static string AssetCatalogPath => PrismDataPaths.File("asset_catalog.txt");
    private static string DressColorTextureIndexPath => PrismDataPaths.File("prism_dress_col_texture_index.tsv");
    private static string AccessoryColorTextureIndexPath => PrismDataPaths.File("prism_acce_col_texture_index.tsv");
    private static string MaterialTextureIndexPath => PrismDataPaths.File("prism_material_texture_index.tsv");
    private const string LiveVideoStageCandidatePath = @"C:\Users\Akuuus\Desktop\prism_live_video_stage_candidates.tsv";
    private const string LiveVideoMidframeRoot = @"C:\Users\Akuuus\Desktop\prism_exported_live_videos_all\midframes";
    private static readonly bool EnableVerboseRendererLogs = false;
    private static readonly bool EnableVerboseMaterialMigrationLogs = false;
    private static readonly bool EnableMaterialSummaryLogs = false;
    private static readonly bool EnableCatalogTextureLogs = false;
    private static readonly bool EnableLoadLifecycleLogs = false;
    private static readonly bool EnableAccessoryAttachLogs = false;
    private static readonly bool EnablePartBindingLogs = false;
    private static readonly bool EnableTPoseSampling = false;
    private static readonly bool EnableFaceBoneDiagnostics = false;
#if UNITY_EDITOR
    private static readonly bool EnableLoadPerfLogs = System.Environment.GetCommandLineArgs().Contains("-prismTracePartLoading");
#else
    private static readonly bool EnableLoadPerfLogs = true; // Player.log hitch diagnostics
#endif
    private static bool BodyMeshProbeEnabled =>
        System.Environment.GetCommandLineArgs().Contains("-prismBodyMeshProbe");
#if UNITY_EDITOR
    private const long LoadPerfThresholdMs = 120;
#else
    private const long LoadPerfThresholdMs = 40; // Player: log more hitches
#endif
    private static readonly bool EnableWhiteMaterialDiagnostics = false;
    private static readonly bool EnableWhiteMaterialCatalogCandidates = false;
    private static readonly bool LightweightLiveUnitySceneLoading = true;
    /// <summary>Unity .unity AB scenes deserialize thousands of game scripts and freeze Editor. Off by default.</summary>
    public static bool AllowHeavyUnitySceneLoads = false;
    private bool _dressColorTextureIndexLoaded;
    private bool _accessoryColorTextureIndexLoaded;
    private bool _materialTextureIndexLoaded;
    private bool _materialAssetIndexLoaded;
    private bool _textureAssetIndexLoaded;
    private bool _materialAssetIndexComplete;
    private bool _textureAssetIndexComplete;
    private System.Threading.Tasks.Task<TextureCatalogSnapshot> _textureCatalogWarmup;
    private Coroutine _springRefreshCoroutine;
    private Coroutine _relaxedPoseRefreshCoroutine;
    private int _springRefreshVersion;
    private int _springRefreshSuspendCount;
    private int _springRefreshQuietFramesOverride;
    private int _materialRestoreDiagnosticLines;
    private int _headEyeRuntimeDiagnosticLines;
    private Dictionary<string, List<MaterialTextureIndexEntry>> _materialTextureIndex = new(System.StringComparer.OrdinalIgnoreCase);
    private System.Threading.Tasks.Task<Dictionary<string, List<MaterialTextureIndexEntry>>> _materialTextureIndexWarmup;
    public GameObject CurrentModel => _modelRoot;
    public GameObject CurrentScene => _sceneInstance;
    internal PrismSceneLighting SceneLighting { get; private set; }
    public bool IsSpringPhysicsRefreshPending => _springRefreshCoroutine != null;
    public List<string> CurrentHeadEyeRendererNames
    {
        get
        {
            var result = new List<string>();
            foreach (var renderer in GetCurrentHeadEyeRenderers())
                result.Add(renderer.gameObject.name + (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null ? $" / {smr.sharedMesh.name}" : ""));
            return result;
        }
    }

    static System.Diagnostics.Stopwatch StartPerf() =>
        EnableLoadPerfLogs ? System.Diagnostics.Stopwatch.StartNew() : null;

    static void LogPerf(string label, System.Diagnostics.Stopwatch sw)
    {
        if (!EnableLoadPerfLogs || sw == null) return;
        sw.Stop();
        if (sw.ElapsedMilliseconds >= LoadPerfThresholdMs)
            Debug.Log($"[Perf] {label}: {sw.ElapsedMilliseconds}ms");
    }

    public void EnsureModelSpecificHumanoidAvatar()
    {
        if (!EnableRuntimeHumanoidAvatarBuild)
            return;

        if (_modelRoot == null)
            return;

        var animator = _modelRoot.GetComponent<Animator>();
        if (animator == null)
            return;

        var currentAvatar = animator.avatar;
        if (currentAvatar != null &&
            currentAvatar.isValid &&
            currentAvatar.isHuman &&
            !currentAvatar.name.Equals(GameHumanoidAvatarName, System.StringComparison.OrdinalIgnoreCase))
            return;

        var searchRoot = _skeletonRoot != null ? _skeletonRoot.gameObject : _modelRoot;
        var humanoidHips = searchRoot.GetComponentsInChildren<Transform>(true)
            .FirstOrDefault(t => t.name.Equals("Hips", System.StringComparison.OrdinalIgnoreCase));
        var runtimeAvatar = BuildRuntimeHumanoidAvatarForCurrentBody(humanoidHips);
        if (runtimeAvatar == null)
            return;

        animator.avatar = runtimeAvatar;
        animator.enabled = true;
        animator.Rebind();
        animator.Update(0f);
        _avatar = runtimeAvatar;
        Debug.Log("[CharLoader] Replaced shared game Avatar with model-specific Runtime Avatar before animation playback");
        LogHumanoidAvatarPoseSummary(animator, runtimeAvatar);
    }

    // Compatibility entry point used by older Live diagnostics/export callers.
    public bool UseSharedGameHumanoidAvatarForLivePreview() => UseGameHumanoidAvatarForPreview();

    public bool UseGameHumanoidAvatarForPreview()
    {
        if (_modelRoot == null)
            return false;

        var animator = _modelRoot.GetComponent<Animator>();
        if (animator == null)
            animator = _modelRoot.AddComponent<Animator>();

        var shared = LoadGameHumanoidAvatar();
        if (shared == null || !shared.isValid || !shared.isHuman)
            return false;

        if (animator.avatar == shared)
        {
            _avatar = shared;
            return true;
        }
        animator.avatar = shared;
        animator.enabled = true;
        animator.Rebind();
        animator.Update(0f);
        _avatar = shared;
        Debug.Log($"[CharLoader] Humanoid playback using original game Avatar: {shared.name}");
        return true;
    }

    public bool OriginalGameShaders
    {
        get => UseOriginalGameShaders;
        set
        {
            if (UseOriginalGameShaders == value)
                return;
            UseOriginalGameShaders = value;
            if (value)
            {
                RecoveredPrismShaderGlobals.Initialize();
                RecoveredPrismOriginalShaders.Preload();
                // Whole-model original path: body/face/hair/acce on; eyes stay Prism bridge
                // (recovered Anim2D3D/EyeBall is stripped white in this viewer).
                if (!UseOriginalBodyShaders && !UseOriginalHeadShaders && !UseOriginalHairShaders && !UseOriginalAccessoryShaders)
                {
                    UseOriginalBodyShaders = true;
                    UseOriginalHeadShaders = true;
                    UseOriginalHairShaders = true;
                    UseOriginalAccessoryShaders = true;
                    UseOriginalHeadEyeShaders = false;
                    UseOriginalHeadBrowShaders = true;
                    UseOriginalHeadFaceShaders = true;
                    UseOriginalHeadMaskShaders = true;
                }
                Debug.Log("[CharLoader] Original game shaders ON " +
                          $"(body={UseOriginalBodyShaders}, head={UseOriginalHeadShaders}, " +
                          $"hair={UseOriginalHairShaders}, acce={UseOriginalAccessoryShaders}, " +
                          $"eye={UseOriginalHeadEyeShaders}/Prism bridge, brow={UseOriginalHeadBrowShaders}, " +
                          $"face={UseOriginalHeadFaceShaders}, mask={UseOriginalHeadMaskShaders})");
            }
            else
            {
                Debug.Log("[CharLoader] Original game shaders OFF → default PBR (URP Lit/Standard + original colors)");
                // Drop cached Prism→Prism migrations so OFF path always rebuilds PBR mats.
                _materialMigrationCache.Clear();
            }
            // Spread FixMaterials across frames: synchronous LoadCatalogMaterial/LoadWithDeps freezes toggle.
            ScheduleRefreshCharacterPreviewMaterials();
            RecoveredPrismRendererFeature.InvalidateDrawList();
        }
    }

    public bool OriginalBodyShaders
    {
        get => UseOriginalBodyShaders;
        set
        {
            if (UseOriginalBodyShaders == value) return;
            UseOriginalBodyShaders = value;
            if (value) UseOriginalGameShaders = true;
            RefreshCharacterPreviewMaterials();
        }
    }

    public bool OriginalHeadShaders
    {
        get => UseOriginalHeadShaders;
        set
        {
            if (UseOriginalHeadShaders == value) return;
            UseOriginalHeadShaders = value;
            if (value) UseOriginalGameShaders = true;
            RefreshCharacterPreviewMaterials();
        }
    }

    public bool OriginalHairShaders
    {
        get => UseOriginalHairShaders;
        set
        {
            if (UseOriginalHairShaders == value) return;
            UseOriginalHairShaders = value;
            if (value) UseOriginalGameShaders = true;
            RefreshCharacterPreviewMaterials();
        }
    }

    public bool OriginalHeadEyeShaders
    {
        get => UseOriginalHeadEyeShaders;
        set
        {
            if (UseOriginalHeadEyeShaders == value) return;
            UseOriginalHeadEyeShaders = value;
            if (value) { UseOriginalGameShaders = true; UseOriginalHeadShaders = true; }
            RefreshCharacterPreviewMaterials();
        }
    }

    public bool OriginalHeadBrowShaders
    {
        get => UseOriginalHeadBrowShaders;
        set
        {
            if (UseOriginalHeadBrowShaders == value) return;
            UseOriginalHeadBrowShaders = value;
            if (value) { UseOriginalGameShaders = true; UseOriginalHeadShaders = true; }
            RefreshCharacterPreviewMaterials();
        }
    }

    public bool OriginalHeadFaceShaders
    {
        get => UseOriginalHeadFaceShaders;
        set
        {
            if (UseOriginalHeadFaceShaders == value) return;
            UseOriginalHeadFaceShaders = value;
            if (value) { UseOriginalGameShaders = true; UseOriginalHeadShaders = true; }
            RefreshCharacterPreviewMaterials();
        }
    }

    public bool OriginalHeadMaskShaders
    {
        get => UseOriginalHeadMaskShaders;
        set
        {
            if (UseOriginalHeadMaskShaders == value) return;
            UseOriginalHeadMaskShaders = value;
            if (value) { UseOriginalGameShaders = true; UseOriginalHeadShaders = true; }
            RefreshCharacterPreviewMaterials();
        }
    }

    public bool OriginalAccessoryShaders
    {
        get => UseOriginalAccessoryShaders;
        set
        {
            if (UseOriginalAccessoryShaders == value) return;
            UseOriginalAccessoryShaders = value;
            if (value) UseOriginalGameShaders = true;
            RefreshCharacterPreviewMaterials();
        }
    }

    public void SetOriginalShaderParts(bool body, bool head, bool hair, bool accessories,
        bool headEye = false, bool headBrow = true, bool headFace = true, bool headMask = true)
    {
        UseOriginalBodyShaders = body;
        UseOriginalHeadShaders = head;
        UseOriginalHairShaders = hair;
        UseOriginalAccessoryShaders = accessories;
        UseOriginalHeadEyeShaders = headEye;
        UseOriginalHeadBrowShaders = headBrow;
        UseOriginalHeadFaceShaders = headFace;
        UseOriginalHeadMaskShaders = headMask;
        UseOriginalGameShaders = body || head || hair || accessories;
        if (UseOriginalGameShaders)
        {
            RecoveredPrismShaderGlobals.Initialize();
            RecoveredPrismOriginalShaders.Preload();
        }
        Debug.Log("[CharLoader] Original parts " +
                  $"(body={body}, head={head}, hair={hair}, acce={accessories}, " +
                  $"eye={headEye}, brow={headBrow}, face={headFace}, mask={headMask})");
        RefreshCharacterPreviewMaterials();
    }

    void RefreshCharacterPreviewMaterials()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Debug.Log("[CharLoader] RefreshCharacterPreviewMaterials begin");
        if (_bodyInstance != null)
        {
            FixMaterials(_bodyInstance);
            Debug.Log($"[CharLoader] Refresh materials Body done {sw.ElapsedMilliseconds}ms");
        }
        if (_headInstance != null)
        {
            FixMaterials(_headInstance);
            Debug.Log($"[CharLoader] Refresh materials Head done {sw.ElapsedMilliseconds}ms");
        }
        if (_hairInstance != null)
        {
            FixMaterials(_hairInstance);
            Debug.Log($"[CharLoader] Refresh materials Hair done {sw.ElapsedMilliseconds}ms");
        }
        foreach (var accessory in _accessoryInstances.Values)
        {
            if (accessory != null)
                FixMaterials(accessory);
        }
        Debug.Log($"[CharLoader] RefreshCharacterPreviewMaterials total {sw.ElapsedMilliseconds}ms");
        RecoveredPrismRendererFeature.InvalidateDrawList();
    }

    private Coroutine _refreshPreviewMaterialsCo;

    void ScheduleRefreshCharacterPreviewMaterials()
    {
        if (!isActiveAndEnabled)
        {
            RefreshCharacterPreviewMaterials();
            return;
        }
        if (_refreshPreviewMaterialsCo != null)
            StopCoroutine(_refreshPreviewMaterialsCo);
        _refreshPreviewMaterialsCo = StartCoroutine(RefreshCharacterPreviewMaterialsAsync());
    }

    IEnumerator RefreshCharacterPreviewMaterialsAsync()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Debug.Log("[CharLoader] RefreshCharacterPreviewMaterials async begin");
        yield return null; // let UI paint "Original ON" before heavy work

        if (_bodyInstance != null)
        {
            FixMaterials(_bodyInstance);
            Debug.Log($"[CharLoader] Refresh materials Body done {sw.ElapsedMilliseconds}ms");
            yield return null;
        }
        if (_headInstance != null)
        {
            FixMaterials(_headInstance);
            Debug.Log($"[CharLoader] Refresh materials Head done {sw.ElapsedMilliseconds}ms");
            yield return null;
        }
        if (_hairInstance != null)
        {
            FixMaterials(_hairInstance);
            Debug.Log($"[CharLoader] Refresh materials Hair done {sw.ElapsedMilliseconds}ms");
            yield return null;
        }
        foreach (var accessory in _accessoryInstances.Values)
        {
            if (accessory == null) continue;
            FixMaterials(accessory);
            yield return null;
        }

        Debug.Log($"[CharLoader] RefreshCharacterPreviewMaterials async total {sw.ElapsedMilliseconds}ms");
        RecoveredPrismRendererFeature.InvalidateDrawList();
        _refreshPreviewMaterialsCo = null;
    }

    public void RefreshCharacterMaterials()
    {
        if (_bodyInstance != null) FixMaterials(_bodyInstance);
        if (_headInstance != null) FixMaterials(_headInstance);
        if (_hairInstance != null) FixMaterials(_hairInstance);
        foreach (var accessory in _accessoryInstances.Values)
            if (accessory != null)
                FixMaterials(accessory);
    }

    public GameObject GetSceneExportRoot()
    {
        // A blocked/index-only Unity scene has no instantiated hierarchy.
        // Do not manufacture an empty root and scan every loaded renderer each
        // time UI/material/export code asks for a scene.
        if (_sceneIndexOnlySelection)
            return null;

        if (_sceneInstance != null && _sceneInstance.GetComponentsInChildren<Renderer>(true).Length > 0)
            return _sceneInstance;

        if (_sceneInstance == null)
            _sceneInstance = new GameObject("Scene_" + (_loadedUnityScene.IsValid() ? _loadedUnityScene.name : "Export"));

        var movedRoots = 0;
        var rendererCount = 0;
        var sourceRoots = new List<GameObject>();

        if (_hasLoadedUnityScene && _loadedUnityScene.IsValid() && _loadedUnityScene.isLoaded)
        {
            var roots = _loadedUnityScene.GetRootGameObjects();
            foreach (var root in roots)
                if (IsSceneExportCandidateRoot(root))
                    sourceRoots.Add(root);
        }

        if (sourceRoots.Count == 0)
        {
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var scene = SceneManager.GetSceneAt(i);
                if (!scene.IsValid() || !scene.isLoaded)
                    continue;

                var roots = scene.GetRootGameObjects();
                foreach (var root in roots)
                    if (IsSceneExportCandidateRoot(root))
                        sourceRoots.Add(root);
            }
        }

        if (sourceRoots.Count == 0)
        {
            var globalRenderers = FindObjectsByType<Renderer>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            var globalRoots = new HashSet<GameObject>();
            foreach (var renderer in globalRenderers)
            {
                if (!IsSceneExportCandidateRenderer(renderer))
                    continue;

                var root = renderer.transform.root != null ? renderer.transform.root.gameObject : renderer.gameObject;
                if (IsSceneExportCandidateRoot(root))
                    globalRoots.Add(root);
            }
            sourceRoots.AddRange(globalRoots);
            Debug.Log($"[CharLoader] Global scene export scan: renderers={globalRenderers.Length}, candidateRoots={sourceRoots.Count}");
        }

        foreach (var root in sourceRoots)
        {
            if (root == null || root == _sceneInstance)
                continue;

            var renderers = root.GetComponentsInChildren<Renderer>(true).Length;
            if (renderers == 0)
                continue;

            rendererCount += renderers;
            root.transform.SetParent(_sceneInstance.transform, true);
            movedRoots++;
        }

        if (rendererCount > 0)
            Debug.Log($"[CharLoader] Rebuilt scene export root: movedRoots={movedRoots}, renderers={rendererCount}, loadedScene={_loadedUnityScene.name}");
        else
            Debug.LogWarning($"[CharLoader] Scene export root has no renderers. sceneRoot={_sceneInstance}, loadedScene={_loadedUnityScene.name}, loaded={_hasLoadedUnityScene}, sourceRoots={sourceRoots.Count}");

        return _sceneInstance;
    }

    bool IsSceneExportCandidateRoot(GameObject root)
    {
        if (root == null || root == _sceneInstance || root == _modelRoot)
            return false;

        var name = root.name;
        if (name == "CharacterModel" ||
            name == "Prism Preview Light" ||
            name == "Scene Preview Key Light" ||
            name == "Scene Preview Rim Light" ||
            name == "Scene Preview Fill Light" ||
            name == "EventSystem" ||
            name == "Main Camera" ||
            name == "Directional Light")
            return false;

        if (root.GetComponent<ViewerUI>() != null ||
            root.GetComponent<CharacterLoader>() != null ||
            root.GetComponent<CharacterDatabase>() != null ||
            root.GetComponent<OrbitCamera>() != null)
            return false;

        return root.GetComponentsInChildren<Renderer>(true).Length > 0;
    }

    bool IsSceneExportCandidateRenderer(Renderer renderer)
    {
        if (renderer == null || renderer.transform == null)
            return false;

        if (_modelRoot != null && renderer.transform.IsChildOf(_modelRoot.transform))
            return false;
        if (_sceneInstance != null && renderer.transform.IsChildOf(_sceneInstance.transform))
            return false;

        var root = renderer.transform.root != null ? renderer.transform.root.gameObject : renderer.gameObject;
        if (root == null)
            return false;

        var rootName = root.name;
        if (rootName == "CharacterModel" ||
            rootName == "Prism Preview Light" ||
            rootName == "EventSystem" ||
            rootName == "Main Camera" ||
            rootName == "Directional Light")
            return false;

        return true;
    }
    public bool BodyVisible
    {
        get => _bodyVisible;
        set { _bodyVisible = value; SetRenderersVisible(_bodyInstance, value); RestoreCostumeFacePaintVisibility(); RecoveredPrismRendererFeature.InvalidateDrawList(); }
    }
    public bool HeadVisible
    {
        get => _headVisible;
        set
        {
            _headVisible = value;
            SetRenderersVisible(_headInstance, value);
            // Outfit assembly re-shows the head after LoadHead. Keep its
            // eye/mouth control meshes out of ordinary color/depth rendering:
            // the native bridge submits them separately as stencil writers.
            if (value) FixHeadMaskRenderers(_headInstance);
            RestoreHeadBlushVisibility();
            RecoveredPrismRendererFeature.InvalidateDrawList();
        }
    }
    public bool HasHeadBlushOverlay => _headBlushRenderers.Count > 0;
    public bool HeadBlushVisible
    {
        get => _headBlushRenderers.Values.Any(visible => visible);
        set
        {
            foreach (var renderer in _headBlushRenderers.Keys.ToArray())
                _headBlushRenderers[renderer] = value;
            RestoreHeadBlushVisibility();
            RecoveredPrismRendererFeature.InvalidateDrawList();
        }
    }

    public bool IsHeadBlushSuppressed(Renderer renderer) =>
        renderer != null && _headBlushRenderers.TryGetValue(renderer, out var visible) && !visible;

    public bool HasCostumeFacePaint => _costumeFacePaintRenderers.Count > 0;
    public bool CostumeFacePaintVisible
    {
        get => _costumeFacePaintVisible;
        set
        {
            if (_costumeFacePaintVisible == value) return;
            _costumeFacePaintVisible = value;
            RestoreCostumeFacePaintVisibility();
            RecoveredPrismRendererFeature.InvalidateDrawList();
        }
    }

    public bool IsCostumeFacePaintSuppressed(Renderer renderer) =>
        renderer != null && _costumeFacePaintRenderers.TryGetValue(renderer, out var authoredVisible) &&
        (!authoredVisible || !_bodyVisible || !_costumeFacePaintVisible);

    void CaptureCostumeFacePaintVisibility(GameObject body)
    {
        _costumeFacePaintRenderers.Clear();
        _costumeFacePaintFollowers.Clear();
        if (body == null) return;
        foreach (var renderer in body.GetComponentsInChildren<Renderer>(true))
        {
            // Use the verified face-option group, not the generic "cheek"
            // mesh/material name (which also names blush and other overlays).
            for (var parent = renderer.transform; parent != null && parent != body.transform; parent = parent.parent)
                if (parent.name.StartsWith("M_FaceOp_02_penki_", System.StringComparison.OrdinalIgnoreCase))
                {
                    _costumeFacePaintRenderers[renderer] = renderer.enabled;
                    var follower = parent.GetComponent<PrismFaceOptionFollower>();
                    if (follower == null) follower = parent.gameObject.AddComponent<PrismFaceOptionFollower>();
                    follower.Configure(null);
                    _costumeFacePaintFollowers.Add(follower);
                    break;
                }
        }
    }

    void RestoreCostumeFacePaintVisibility()
    {
        foreach (var pair in _costumeFacePaintRenderers)
            if (pair.Key != null) pair.Key.enabled = pair.Value && _bodyVisible && _costumeFacePaintVisible;
    }

    void BindCostumeFacePaintToFace()
    {
        var faceHead = _headInstance != null ? FindLocalFaceHeadRoot(_headInstance.transform) : null;
        foreach (var follower in _costumeFacePaintFollowers)
            if (follower != null) follower.Configure(faceHead);
    }

    public void ApplyCostumeFacePaintPose()
    {
        foreach (var follower in _costumeFacePaintFollowers)
            if (follower != null && follower.enabled) follower.ApplyNow();
    }

    void CaptureHeadBlushVisibility(GameObject root)
    {
        _headBlushRenderers.Clear();
        if (root == null) return;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || !string.Equals(renderer.name, "cheek", System.StringComparison.OrdinalIgnoreCase)) continue;
            for (var parent = renderer.transform.parent; parent != null && parent != root.transform; parent = parent.parent)
            {
                if (!string.Equals(parent.name, "Blush", System.StringComparison.OrdinalIgnoreCase)) continue;
                _headBlushRenderers[renderer] = renderer.enabled;
                break;
            }
        }
    }

    void RestoreHeadBlushVisibility()
    {
        foreach (var pair in _headBlushRenderers)
            if (pair.Key != null) pair.Key.enabled = _headVisible && pair.Value;
    }
    public bool HairVisible
    {
        get => _hairVisible;
        set { _hairVisible = value; SetRenderersVisible(_hairInstance, value); }
    }
    public bool AccessoryVisible
    {
        get => _accessoryVisible;
        set
        {
            _accessoryVisible = value;
            foreach (var accessory in _accessoryInstances.Values)
                SetRenderersVisible(accessory, value);
        }
    }

    void Awake()
    {
        if (_homeActorLoader) { EnsureFallbackMaterial(); return; }
        if (Instance != null) { Destroy(gameObject); return; }
        Instance = this;
        Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        // Restore the recovered game-material path before any model materials are
        // loaded. Without this, the UI defaults to Prism/Toon even though the
        // original-shader path is the intended Player default.
        EnableOriginalGameShadersDefault();
        EnsureFallbackMaterial();
        // Metadata only, no model instantiation or game-bundle loading. Overlap
        // its worker with the database/start screen instead of starting the
        // first catalog read only after the user selects a character.
        if(Application.isPlaying)
        {
            BeginTextureCatalogWarmup();
            BeginMaterialTextureIndexWarmup();
        }
    }

    void EnsureFallbackMaterial()
    {
        if (_fallbackMat != null)
            return;

        var template = PrismShaderBootstrap.ViewerUnlitTemplate;
        if (template != null && template.shader != null)
        {
            _fallbackMat = new Material(template)
            {
                name = "PrismFallbackMat",
                hideFlags = HideFlags.HideAndDontSave
            };
            if (_fallbackMat.HasProperty("_Color"))
                _fallbackMat.SetColor("_Color", new Color(0.8f, 0.75f, 0.7f, 1f));
            else
                _fallbackMat.color = new Color(0.8f, 0.75f, 0.7f, 1f);
            Debug.Log($"[CharLoader] Fallback material ready: shader={_fallbackMat.shader.name} source=Resources");
            return;
        }

        var shader = FindFirstSupportedShader(
            "Prism/ViewerUnlit",
            "Universal Render Pipeline/Unlit",
            "Unlit/Color",
            "Unlit/Texture",
            "Sprites/Default",
            "UI/Default",
            "Standard",
            "Hidden/InternalErrorShader");

        if (shader == null)
        {
            // Last resort: create material without throwing so player can still load models.
            Debug.LogError("[CharLoader] No fallback shader found in player build. Materials may be pink/missing.");
            return;
        }

        _fallbackMat = new Material(shader)
        {
            name = "PrismFallbackMat",
            color = new Color(0.8f, 0.75f, 0.7f)
        };
        Debug.Log($"[CharLoader] Fallback material ready: shader={shader.name}");
    }

    // 闂佸啿鍘滈崑鎾绘煃閸忓浜鹃梺鍐插帨閸?Public API: per-part loading 闂佸啿鍘滈崑鎾绘煃閸忓浜鹃梺鍐插帨閸?

    public void LoadBody(CharacterDatabase.BundleEntry entry)
    {
        var totalPerf = StartPerf();
        Debug.Log($"[CharLoader] LoadBody: {entry.BundleName}");
        EnsureModelRoot();
        SetCurrentCharacterIdFromEntry(entry);
        var bodyPrefabKey = GetPrefabCacheKey(entry);
        if (_bodyInstance != null &&
            string.Equals(_currentBodyPrefabKey, bodyPrefabKey, System.StringComparison.OrdinalIgnoreCase))
        {
            _materialRestoreDiagnosticLines = 0;
            _headEyeRuntimeDiagnosticLines = 0;
            _materialMigrationCache.Clear();
            FixMaterials(_bodyInstance);
            EnsureRenderersEnabled(_bodyInstance);
            RestoreCostumeFacePaintVisibility();
            LogMaterialRestoreDiagnostics(_bodyInstance, "BodyRefresh");
            if (BodyMeshProbeEnabled)
                DumpRendererState(_bodyInstance, "BODY_PROBE_" + entry.BundleName, true);
            return;
        }

        // A graph still bound to the old skeleton must not survive its removal.
        // Stop before detaching retained face/hair rigs or rebinding the Avatar.
        AnimationPlayer.Instance?.Stop();
        RestoreCharacterProportionsForBinding();
        var stepPerf = StartPerf();
        ClearBody();
        LogPerf("LoadBody/ClearBody", stepPerf);
        // ClearBody removes only the replaced part's originals. Head/hair can
        // remain in PBR preview and still need their original material on toggle.
        _materialRestoreDiagnosticLines = 0;
        _headEyeRuntimeDiagnosticLines = 0;
        _materialMigrationCache.Clear();

        stepPerf = StartPerf();
        var prefab = LoadPrefab(entry);
        LogPerf("LoadBody/LoadPrefab " + entry.BundleName, stepPerf);
        if (prefab == null) return;

        if (System.Environment.GetCommandLineArgs().Contains("-prismFacePartsProbe"))
        {
            foreach (var renderer in prefab.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null || renderer.name.IndexOf("cheek", System.StringComparison.OrdinalIgnoreCase) < 0) continue;
                var chain = "";
                for (var t = renderer.transform; t != null && t != prefab.transform; t = t.parent)
                    chain = t.name + "[active=" + t.gameObject.activeSelf + "]/" + chain;
                Debug.Log("[FacePartsProbe] original body cheek path=" + chain + " enabled=" + renderer.enabled +
                    " material=" + (renderer.sharedMaterial != null ? renderer.sharedMaterial.name : "null"));
            }
        }

        // Record bone names from prefab before instantiating
        var prefabBoneNames = new Dictionary<string, string[]>();
        var prefabSmrs = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (var pSmr in prefabSmrs)
        {
            var key = pSmr.gameObject.name + "_" + (pSmr.sharedMesh ? pSmr.sharedMesh.name : "null");
            var names = SnapshotSkinBoneNames(pSmr);
            prefabBoneNames[key] = names;
        }

        _bodyBundle = BundleManager.Instance.LoadWithDeps(entry.BundleName);
        stepPerf = StartPerf();
        _bodyInstance = Instantiate(prefab);
        _bodyInstance.name = "Body";
        _bodyInstance.transform.SetParent(_modelRoot.transform, false);
        CaptureCostumeFacePaintVisibility(_bodyInstance);
        MagicaClothRuntimeActivator.NeutralizeAutoBuild(_bodyInstance);
        _currentBodyPrefabKey = bodyPrefabKey;
        _currentBodyDressId = ExtractDressIdFromEntry(entry);
        LogPerf("LoadBody/Instantiate", stepPerf);

        // Body provides the skeleton
        _skeletonRoot = _bodyInstance.transform;
        stepPerf = StartPerf();
        _boneMap.Clear();
        CollectTransforms(_skeletonRoot, _boneMap);
        LogPerf("LoadBody/CollectTransforms", stepPerf);
        if (EnableLoadLifecycleLogs)
            Debug.Log($"[CharLoader] Bone map: {_boneMap.Count} transforms");

        // Recover null bones on body SMRs using prefab bone names
        stepPerf = StartPerf();
        RecoverSmrBones(_bodyInstance, prefabBoneNames);
        LogPerf("LoadBody/RecoverSmrBones", stepPerf);

        // Setup Animator + Avatar + T-pose
        stepPerf = StartPerf();
        SetupAvatarAndPose();
        var restHead = FindAccessoryBodyTargetBone();
        _hasBodyHeadRest = restHead != null;
        if (_hasBodyHeadRest)
            _bodyHeadRestModelToLocal = restHead.worldToLocalMatrix * _modelRoot.transform.localToWorldMatrix;
        LogPerf("LoadBody/SetupAvatarAndPose", stepPerf);

        // Fix materials
        stepPerf = StartPerf();
        FixMaterials(_bodyInstance);
        EnsureRenderersEnabled(_bodyInstance);
        LogMaterialRestoreDiagnostics(_bodyInstance, "Body");
        LogPerf("LoadBody/FixMaterials", stepPerf);
        SetRenderersVisible(_bodyInstance, true);
        _bodyVisible = true;
        RestoreCostumeFacePaintVisibility();
        if (EnableVerboseRendererLogs || BodyMeshProbeEnabled)
            DumpRendererState(_bodyInstance, BodyMeshProbeEnabled ? "BODY_PROBE_" + entry.BundleName : "BODY", BodyMeshProbeEnabled);

        // Re-attach any existing head/hair to new skeleton
        if (_headInstance)
        {
            FixHeadMaskRenderers(_headInstance);
            DisableInactiveHeadExpressionMeshes(_headInstance);
            stepPerf = StartPerf();
            AttachToSkeleton(_headInstance, false, true, false);
            LogPerf("LoadBody/ReattachHead", stepPerf);
            SetRenderersVisible(_headInstance, _headVisible);
            EnableBaseHeadRenderers(_headInstance);
            RestoreHeadBlushVisibility();
            FixHeadMaskRenderers(_headInstance);
            DisableInactiveHeadExpressionMeshes(_headInstance);
            DumpHeadEyeRuntimeBinding(_headInstance, "ReattachHead");
            DumpHeadRenderState(_headInstance);
        }
        if (_hairInstance)
        {
            stepPerf = StartPerf();
            AttachToSkeleton(_hairInstance);
            RestoreHairOriginalBoneBindings(_hairInstance);
            LogPerf("LoadBody/ReattachHair", stepPerf);
            PreserveHairAcceHelperHierarchy();
            SetRenderersVisible(_hairInstance, _hairVisible);
        }
        foreach (var pair in _accessoryInstances)
        {
            var accessory = pair.Value;
            stepPerf = StartPerf();
            _accessoryEntries.TryGetValue(pair.Key, out var accessoryEntry);
            AttachAccessoryInstance(accessory, accessoryEntry);
            LogPerf("LoadBody/ReattachAccessory", stepPerf);
            SetRenderersVisible(accessory, _accessoryVisible);
        }

        // Game AssembleCharacter-like body shape params (height/bust/head) for Magica groups.
        if (!string.IsNullOrEmpty(_currentCharacterId))
            PrismCharacterBodyParams.ApplyToModel(_modelRoot, _currentCharacterId, log: true);

        // Reattaching an already-loaded head/hair can rebind the Animator and
        // restore the source T-pose. Preserve that authored T-pose only after
        // every retained part has been attached to the replacement body.
        BindCostumeFacePaintToFace();
        ApplyGameCharacterProportions();
        QueueRelaxedPreviewPoseRefresh();
        QueueSpringBonePhysicsRefresh();
        LogPerf("LoadBody/TOTAL " + entry.BundleName, totalPerf);
        // During batched auto-load, frame once at the end instead of after every part.
        if (_springRefreshSuspendCount <= 0)
            FrameModelForViewer("LoadBody");
        Debug.Log("[CharLoader] Body loaded");
    }

    public void LoadHead(CharacterDatabase.BundleEntry entry)
    {
        var totalPerf = StartPerf();
        Debug.Log($"[CharLoader] LoadHead: {(entry != null ? entry.BundleName : "null")}");
        if (entry == null)
        {
            Debug.LogError("[CharLoader] LoadHead aborted: entry is null");
            return;
        }
        EnsureModelRoot();
        SetCurrentCharacterIdFromEntry(entry);
        var headPrefabKey = GetPrefabCacheKey(entry);
        if (_headInstance != null &&
            string.Equals(_currentHeadPrefabKey, headPrefabKey, System.StringComparison.OrdinalIgnoreCase))
        {
            Debug.Log("[CharLoader] LoadHead skipped: same prefab already loaded");
            return;
        }

        RestoreCharacterProportionsForBinding();
        var stepPerf = StartPerf();
        ClearHead();
        LogPerf("LoadHead/ClearHead", stepPerf);
        _materialRestoreDiagnosticLines = 0;
        _headEyeRuntimeDiagnosticLines = 0;

        stepPerf = StartPerf();
        var prefab = LoadPrefab(entry);
        LogPerf("LoadHead/LoadPrefab " + entry.BundleName, stepPerf);
        if (prefab == null)
        {
            Debug.LogError($"[CharLoader] LoadHead failed: prefab null for {entry.BundleName}");
            ApplyGameCharacterProportions();
            return;
        }

        if (System.Environment.GetCommandLineArgs().Contains("-prismFacePartsProbe"))
        {
            foreach (var r in prefab.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || (r.name.IndexOf("cheek", System.StringComparison.OrdinalIgnoreCase) < 0 &&
                    r.name.IndexOf("eyesclera", System.StringComparison.OrdinalIgnoreCase) < 0)) continue;
                var chain = "";
                for (var t = r.transform; t != null && t != prefab.transform; t = t.parent)
                    chain = t.name + "[active=" + t.gameObject.activeSelf + "]/" + chain;
                Debug.Log("[FacePartsProbe] original prefab cheek path=" + chain + " rendererEnabled=" + r.enabled +
                    " kind=" + r.GetType().Name + " position=" + r.transform.localPosition.ToString("F4") +
                    " rotation=" + r.transform.localEulerAngles.ToString("F3") + " scale=" + r.transform.localScale.ToString("F4"));
                foreach (var material in r.sharedMaterials)
                {
                    if (material == null || material.shader == null) continue;
                    Debug.Log("[FacePartsProbe] cheek source=" + material.name + " shader=" + material.shader.name +
                        " queue=" + material.renderQueue + " propertyBlock=" + r.HasPropertyBlock());
                    var shader = material.shader;
                    for (var property = 0; property < shader.GetPropertyCount(); property++)
                    {
                        var name = shader.GetPropertyName(property);
                        var type = shader.GetPropertyType(property);
                        if (type == UnityEngine.Rendering.ShaderPropertyType.Color || type == UnityEngine.Rendering.ShaderPropertyType.Vector)
                            Debug.Log("[FacePartsProbe] cheek " + name + "=" + material.GetVector(name).ToString("F5"));
                        else if (type == UnityEngine.Rendering.ShaderPropertyType.Texture)
                            Debug.Log("[FacePartsProbe] cheek " + name + "=" + material.GetTexture(name)?.name +
                                " scale=" + material.GetTextureScale(name).ToString("F3") + " offset=" + material.GetTextureOffset(name).ToString("F3"));
                        else
                            Debug.Log("[FacePartsProbe] cheek " + name + "=" + material.GetFloat(name));
                    }
                }
            }
        }

        stepPerf = StartPerf();
        _headInstance = Instantiate(prefab);
        CaptureHeadBlushVisibility(_headInstance);
        MagicaClothRuntimeActivator.NeutralizeAutoBuild(_headInstance);
        _headInstance.name = "Head";
        _currentHeadPrefabKey = headPrefabKey;
        LogPerf("LoadHead/Instantiate", stepPerf);

        stepPerf = StartPerf();
        FixMaterials(_headInstance);
        EnsureRenderersEnabled(_headInstance);
        LogMaterialRestoreDiagnostics(_headInstance, "Head");
        LogPerf("LoadHead/FixMaterials", stepPerf);
        FixHeadMaskRenderers(_headInstance);
        DisableInactiveHeadExpressionMeshes(_headInstance);
        stepPerf = StartPerf();
        try
        {
            AttachToSkeleton(_headInstance, false, true, false);
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"[CharLoader] LoadHead AttachToSkeleton failed: {ex.GetType().Name}: {ex.Message} | {ex.StackTrace}");
        }
        LogPerf("LoadHead/AttachToSkeleton", stepPerf);
        DumpHeadEyeRuntimeBinding(_headInstance, "LoadHead");
        SetRenderersVisible(_headInstance, true);
        _headVisible = true;
        EnableBaseHeadRenderers(_headInstance);
        RestoreHeadBlushVisibility();
        FixHeadMaskRenderers(_headInstance);
        DisableInactiveHeadExpressionMeshes(_headInstance);
        var facialController = _modelRoot.GetComponent<PrismFacialController>();
        if (facialController == null)
            facialController = _modelRoot.AddComponent<PrismFacialController>();
        facialController.Bind(_headInstance, CurrentFaceAnimator);
        BindCostumeFacePaintToFace();
        ApplyGameCharacterProportions();
        QueueSpringBonePhysicsRefresh();
        if (EnableVerboseRendererLogs) DumpRendererState(_headInstance, "HEAD");
        DumpHeadRenderState(_headInstance);

        var active = 0;
        foreach (var r in _headInstance.GetComponentsInChildren<Renderer>(true))
            if (r != null && r.enabled && r.gameObject.activeInHierarchy) active++;
        LogPerf("LoadHead/TOTAL " + entry.BundleName, totalPerf);
        Debug.Log($"[CharLoader] Head loaded activeRenderers={active} root={(_headInstance != null ? _headInstance.name : "null")}");
    }

    public void LoadHair(CharacterDatabase.BundleEntry entry)
    {
        var totalPerf = StartPerf();
        Debug.Log($"[CharLoader] LoadHair: {entry.BundleName}");
        EnsureModelRoot();
        SetCurrentCharacterIdFromEntry(entry);
        var hairPrefabKey = GetPrefabCacheKey(entry);
        if (_hairInstance != null &&
            string.Equals(_currentHairPrefabKey, hairPrefabKey, System.StringComparison.OrdinalIgnoreCase))
            return;

        RestoreCharacterProportionsForBinding();
        var stepPerf = StartPerf();
        ClearHair();
        LogPerf("LoadHair/ClearHair", stepPerf);

        stepPerf = StartPerf();
        var prefab = LoadPrefab(entry);
        LogPerf("LoadHair/LoadPrefab " + entry.BundleName, stepPerf);
        if (prefab == null) { ApplyGameCharacterProportions(); return; }

        stepPerf = StartPerf();
        _hairInstance = Instantiate(prefab);
        MagicaClothRuntimeActivator.NeutralizeAutoBuild(_hairInstance);
        _hairInstance.name = "Hair";
        _currentHairPrefabKey = hairPrefabKey;
        var embeddedHairAccessories = EnableEmbeddedHairAccessoryHierarchy(_hairInstance, entry);
        if (embeddedHairAccessories > 0)
            Debug.Log($"[CharLoader] Enabled embedded hair accessory renderers={embeddedHairAccessories} for {GetPrefabContainer(entry)}");
        LogPerf("LoadHair/Instantiate", stepPerf);

        stepPerf = StartPerf();
        FixMaterials(_hairInstance);
        EnsureRenderersEnabled(_hairInstance);
        LogPerf("LoadHair/FixMaterials", stepPerf);
        stepPerf = StartPerf();
        AttachToSkeleton(_hairInstance);
        RestoreHairOriginalBoneBindings(_hairInstance);
        LogPerf("LoadHair/AttachToSkeleton", stepPerf);
        PreserveHairAcceHelperHierarchy();
        SetRenderersVisible(_hairInstance, _hairVisible);
        if (EnableVerboseRendererLogs) DumpRendererState(_hairInstance, "HAIR");
        ReattachHairAccessories();
        ApplyGameCharacterProportions();
        RecoveredPrismRendererFeature.InvalidateDrawList();
        QueueSpringBonePhysicsRefresh(_springRefreshSuspendCount > 0 ? 0 : 8);
        LogPerf("LoadHair/TOTAL " + entry.BundleName, totalPerf);
        if (EnableLoadLifecycleLogs)
            Debug.Log("[CharLoader] Hair loaded");
    }

    /// <summary>Warm AB+prefab cache across frames (game-style prewarm).</summary>
    public bool IsPartPrefetched(CharacterDatabase.BundleEntry entry) => entry != null &&
        TryGetCachedPrefab(GetPrefabCacheKey(entry), out _);

    internal string FindMissingCostumeBodyMesh(CharacterDatabase.BundleEntry entry)
    {
        if (!TryGetCachedPrefab(GetPrefabCacheKey(entry), out var prefab))
            return "身体预制体未读取";
        foreach (var renderer in prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (!renderer.enabled || renderer.sharedMesh != null ||
                renderer.bones.Length == 0 || !renderer.sharedMaterials.Any(m => m != null)) continue;
            // Active, skinned, material-bound surfaces are not empty material
            // holders. Use the authored hierarchy, not the prefab asset's
            // scene-dependent activeInHierarchy.
            var active = true;
            for (var t = renderer.transform; t != null; t = t.parent)
            {
                if (!t.gameObject.activeSelf) { active = false; break; }
                if (t == prefab.transform) break;
            }
            if (active) return renderer.name;
        }
        return null;
    }

    internal bool IsCostumeAssemblyLoaded(CharacterDatabase.BundleEntry body, CharacterDatabase.BundleEntry hair,
        IEnumerable<string> accessoryKeys) => _bodyInstance != null && _hairInstance != null &&
        _headInstance != null && _currentBodyPrefabKey == GetPrefabCacheKey(body) &&
        _currentHairPrefabKey == GetPrefabCacheKey(hair) &&
        new HashSet<string>(_accessoryInstances.Keys).SetEquals(accessoryKeys) &&
        _accessoryInstances.Values.All(instance => instance != null);

    public System.Collections.IEnumerator PrefetchPartAsync(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null) yield break;
        var profileStages = System.Environment.GetCommandLineArgs().Contains("-prismOutfitProfileStages");
        var prefetchClock = profileStages ? System.Diagnostics.Stopwatch.StartNew() : null;
        BeginTextureCatalogWarmup();
        BeginMaterialTextureIndexWarmup();
        GameObject prefab = null;
        yield return LoadPrefabAsync(entry, p => prefab = p);
        if (profileStages) Debug.Log($"[OutfitPrefetch] part={entry.BundleName} phase=prefab wallMs={prefetchClock.ElapsedMilliseconds}");
        yield return FinishTextureCatalogWarmup();
        yield return FinishMaterialTextureIndexWarmup();
        if (profileStages) Debug.Log($"[OutfitPrefetch] part={entry.BundleName} phase=catalog wallMs={prefetchClock.ElapsedMilliseconds}");
        yield return PrefetchCostumeEyeMaterialsAsync(ExtractDressIdFromEntry(entry) ?? _currentBodyDressId);
        if (profileStages) Debug.Log($"[OutfitPrefetch] part={entry.BundleName} phase=ready wallMs={prefetchClock.ElapsedMilliseconds}");
        // Prefab cached; instantiation still happens in LoadBody/Head/Hair.
        if (prefab == null)
            Debug.LogWarning($"[CharLoader] Prefetch failed: {entry.BundleName}");
    }

    IEnumerator PrefetchCostumeEyeMaterialsAsync(string dressId)
    {
        if (string.IsNullOrEmpty(dressId) || BundleManager.Instance == null)
            yield break;
        foreach (var eye in new[] { "M_eye_L_", "M_eye_R_" })
        {
            var name = eye + dressId;
            if (_catalogMaterialCache.ContainsKey(name)) continue;
            var hash = FindCatalogAssetHash("Material", name);
            if (string.IsNullOrEmpty(hash)) continue;
            AssetBundle bundle = null;
            yield return BundleManager.Instance.LoadWithDepsAsync(hash, value => bundle = value);
            if (bundle == null) continue;
            var request = bundle.LoadAssetAsync<Material>(name);
            yield return request;
            var material = request.asset as Material;
            if (material == null)
            {
                request = bundle.LoadAllAssetsAsync<Material>();
                yield return request;
                material = request.allAssets.OfType<Material>().FirstOrDefault(value =>
                    string.Equals(CleanMaterialName(value.name), name, System.StringComparison.OrdinalIgnoreCase));
            }
            _catalogMaterialCache[name] = material;
            if (material != null && material.HasProperty("_UseSpriteAnimation") && material.GetFloat("_UseSpriteAnimation") > 0.5f)
                Debug.Log($"[CharLoader] Costume eye source={name} iris={GetMaterialTextureName(material, "_IrisTex")} sprite={material.GetFloat("_UseSpriteAnimation")} grid={material.GetFloat("_Columns")}x{material.GetFloat("_Rows")} speed={material.GetFloat("_Speed")}");
        }
    }

    public void SuspendSpringPhysicsRefresh()

    {
        _springRefreshSuspendCount++;
        var spring = _modelRoot != null ? _modelRoot.GetComponent<SimpleSpringBonePhysics>() : null;
        if (spring != null) spring.PartLoadingSuspended = true;
        // Invalidate a rebuild coroutine already in progress; it will stop at
        // its next frame boundary and the final rebuild runs after Resume.
        _springRefreshVersion++;
    }

    public void ResumeSpringPhysicsRefresh()
    {
        if (_springRefreshSuspendCount > 0)
            _springRefreshSuspendCount--;
        if (_springRefreshSuspendCount <= 0)
        {
            _springRefreshSuspendCount = 0;
            var spring = _modelRoot != null ? _modelRoot.GetComponent<SimpleSpringBonePhysics>() : null;
            if (spring != null) spring.PartLoadingSuspended = false;
            QueueSpringBonePhysicsRefresh();
        }
    }

    void QueueSpringBonePhysicsRefresh(int quietFramesOverride = 0)
    {
        if (_modelRoot == null) return;
        if (_springRefreshSuspendCount > 0)
        {
            // Parts are still loading; rebuild once after Resume.
            _springRefreshVersion++;
            if (quietFramesOverride > 0)
                _springRefreshQuietFramesOverride = _springRefreshQuietFramesOverride > 0
                    ? Mathf.Min(_springRefreshQuietFramesOverride, quietFramesOverride)
                    : quietFramesOverride;
            return;
        }

        if (!Application.isPlaying)
        {
            RefreshSpringBonePhysics();
            return;
        }

        // Coalesce body/hair/accessory loads that span multiple frames so we do
        // one Reconstruct+Rebuild after the last part settles, not N times.
        _springRefreshVersion++;
        if (quietFramesOverride > 0)
            _springRefreshQuietFramesOverride = _springRefreshQuietFramesOverride > 0
                ? Mathf.Min(_springRefreshQuietFramesOverride, quietFramesOverride)
                : quietFramesOverride;
        if (_springRefreshCoroutine == null)
            _springRefreshCoroutine = StartCoroutine(RefreshSpringBonePhysicsDebounced());
    }

    IEnumerator RefreshSpringBonePhysicsDebounced()
    {
        var seen = _springRefreshVersion;
        // Wait until no new refresh has been requested for several frames.
        // Character switches load body/head/hair/acce across many frames; a longer
        // quiet window avoids Reconstruct+Rebuild thrash mid-load.
        var quietFrames = 0;
        while (true)
        {
            yield return null;
            if (seen != _springRefreshVersion)
            {
                seen = _springRefreshVersion;
                quietFrames = 0;
                continue;
            }

            quietFrames++;
            // Part loads now coalesce quickly, then reconstruction/rebuild runs
            // in frame-sized batches so a long quiet delay is no longer needed.
            var needQuiet = _springRefreshQuietFramesOverride > 0
                ? _springRefreshQuietFramesOverride
                : 8;
            if (quietFrames >= needQuiet)
                break;
        }

        _springRefreshQuietFramesOverride = 0;
        if (_springRefreshSuspendCount > 0)
        {
            _springRefreshCoroutine = null;
            yield break;
        }

        var buildVersion = seen;
        yield return RefreshSpringBonePhysicsRoutine(buildVersion);
        _springRefreshCoroutine = null;
        if (_springRefreshSuspendCount <= 0 && buildVersion != _springRefreshVersion)
            QueueSpringBonePhysicsRefresh();
    }

    IEnumerator ReclaimMagicaBonesAfterBuild()
    {
        yield break;
    }


    void SetCurrentCharacterIdFromEntry(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null) return;
        var id = CharacterDatabase.ExtractCharIdFromEntry(entry);
        if (string.IsNullOrEmpty(id)) return;
        _currentCharacterId = id;
        MagicaClothRuntimeActivator.CurrentCharacterId = id;
    }

    void RefreshSpringBonePhysics()
    {
        var routine = RefreshSpringBonePhysicsRoutine(-1);
        while (routine.MoveNext()) { }
    }

    IEnumerator RefreshSpringBonePhysicsRoutine(int expectedVersion)
    {
        if (_modelRoot == null) yield break;
        if (_springRefreshSuspendCount > 0) yield break;
        var spreadAcrossFrames = Application.isPlaying && expectedVersion >= 0;
        var perf = StartPerf();
        var spring = _modelRoot.GetComponent<SimpleSpringBonePhysics>();
        if (spring == null)
            spring = _modelRoot.AddComponent<SimpleSpringBonePhysics>();
        var springWasEnabled = spring.enabled;
        if (spreadAcrossFrames)
            spring.enabled = false;

        try
        {

        var accessoryPhysicsKey = string.Join(
            ",",
            _accessoryInstances.Keys
                .OrderBy(key => key, System.StringComparer.OrdinalIgnoreCase)
                .Select(key =>
                {
                    _accessoryEntries.TryGetValue(key, out var entry);
                    return key + ":" + (entry?.BundleName ?? "");
                }));
        var rebuildKey = (_currentBodyPrefabKey ?? "") + "|" +
                         (_currentHairPrefabKey ?? "") + "|" +
                         (_currentHeadPrefabKey ?? "") + "|acce=" +
                         accessoryPhysicsKey;
        var sameParts = !string.IsNullOrEmpty(_lastPhysicsRebuildKey) &&
                        string.Equals(_lastPhysicsRebuildKey, rebuildKey, System.StringComparison.OrdinalIgnoreCase);

        // Full reconstruct is expensive. Only run when part set changed or sway shells missing.
        var needsReconstruct = !sameParts;
        if (!needsReconstruct)
        {
            var sway = _modelRoot.GetComponentsInChildren<PRISM.SwayString>(true);
            needsReconstruct = sway == null || sway.Length == 0;
        }
        var phasePerf = StartPerf();
        if (needsReconstruct)
        {
            if (spreadAcrossFrames)
            {
                var reconstruct = PrismRuntimeReconstructor.ReconstructAsync(_modelRoot, false);
                while (reconstruct.MoveNext())
                {
                    if (expectedVersion != _springRefreshVersion || _springRefreshSuspendCount > 0)
                        yield break;
                    yield return reconstruct.Current;
                }
            }
            else
                PrismRuntimeReconstructor.Reconstruct(_modelRoot, !Application.isPlaying);
        }
        LogPerf("SpringPhysics/RuntimeReconstruct", phasePerf);
        if (spreadAcrossFrames) yield return null;
        if (expectedVersion >= 0 && (expectedVersion != _springRefreshVersion || _springRefreshSuspendCount > 0))
            yield break;

        if (!string.IsNullOrEmpty(_currentCharacterId))
            MagicaClothRuntimeActivator.CurrentCharacterId = _currentCharacterId;

        ApplyGameCharacterProportions();

        // Game path: Magica first (PreBuild Initialize). Spring only owns bones Magica did not claim.
        MagicaClothRuntimeActivator.Result magica = default;
        phasePerf = StartPerf();
        if (MagicaClothRuntimeActivator.EnableGameActivation)
        {
            if (!string.IsNullOrEmpty(_currentCharacterId))
                PrismCharacterBodyParams.ApplyToModel(_modelRoot, _currentCharacterId, log: false);
            magica = MagicaClothRuntimeActivator.Activate(_modelRoot, false);
            spring.SetMagicaManagedBones(MagicaClothRuntimeActivator.CollectManagedBones(_modelRoot));
        }
        else
        {
            spring.SetMagicaManagedBones(new System.Collections.Generic.HashSet<Transform>());
        }
        LogPerf("SpringPhysics/MagicaActivation", phasePerf);
        if (spreadAcrossFrames) yield return null;
        if (expectedVersion >= 0 && (expectedVersion != _springRefreshVersion || _springRefreshSuspendCount > 0))
            yield break;

        if (!sameParts)
        {
            spring.ApplyGameFeelDefaults();
            // When Magica owns cloth bones, spring stays as fallback for unclaimed sway only.
            phasePerf = StartPerf();
            if (spreadAcrossFrames)
            {
                var rebuild = spring.RebuildAsync();
                while (rebuild.MoveNext())
                {
                    if (expectedVersion != _springRefreshVersion || _springRefreshSuspendCount > 0)
                        yield break;
                    yield return rebuild.Current;
                }
            }
            else
                spring.Rebuild();
            LogPerf("SpringPhysics/SpringRebuild", phasePerf);
        }
        else
        {
            // Parts unchanged: keep existing spring segments; just reset pose state.
            spring.ResetSimulation(true);
            // Re-claim Magica bones if stagger finished more cloths since last pass.
            if (MagicaClothRuntimeActivator.EnableGameActivation)
                spring.SetMagicaManagedBones(MagicaClothRuntimeActivator.CollectManagedBones(_modelRoot));
        }
        _lastPhysicsRebuildKey = rebuildKey;
        // Game SkirtConstraint post-process (prevents Magica/spring skirt float).
        MagicaClothRuntimeActivator.EnsureSkirtConstraintRunner(_modelRoot);
        // Runtime reconstruction restores authored rest transforms, including
        // horizontal arms. Preserve the authored T-pose after reconstruction,
        // not only immediately after LoadBody.
        QueueRelaxedPreviewPoseRefresh();
        Debug.Log($"[CharLoader] Physics Magica({magica}) sameParts={sameParts} reconstruct={needsReconstruct} springSegments={spring.SegmentCount}");
        LogPerf($"SpringPhysics/Rebuild+Magica({magica}) sameParts={sameParts} reconstruct={needsReconstruct}", perf);
        }
        finally
        {
            if (spreadAcrossFrames && spring != null)
                spring.enabled = springWasEnabled;
        }
    }

    public bool GetHeadEyeRendererVisible(int index)
    {
        var list = GetCurrentHeadEyeRenderers();
        return index >= 0 && index < list.Count && list[index] != null && list[index].enabled && list[index].gameObject.activeInHierarchy;
    }

    public void SetHeadEyeRendererVisible(int index, bool visible)
    {
        var list = GetCurrentHeadEyeRenderers();
        if (index < 0 || index >= list.Count || list[index] == null)
            return;
        list[index].gameObject.SetActive(visible);
        list[index].enabled = visible;
        Debug.Log($"[CharLoader] Eye renderer visible={visible}: {list[index].gameObject.name}");
    }

    List<Renderer> GetCurrentHeadEyeRenderers()
    {
        var result = new List<Renderer>();
        if (_headInstance == null)
            return result;
        foreach (var renderer in _headInstance.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null)
                continue;
            var key = BuildMaterialKey(renderer, renderer.sharedMaterial);
            if (key.Contains("m_eye") || key.Contains(" eye") || key.Contains("_eye") ||
                key.Contains("eyeball") || key.Contains("iris"))
                result.Add(renderer);
        }
        return result;
    }

    public void WakePhysicsAfterAnimationStart()
    {
        if (_modelRoot == null) return;
        var validMagica = 0;
        var managedCount = 0;
        if (MagicaClothRuntimeActivator.EnableGameActivation)
        {
            validMagica = MagicaClothRuntimeActivator.WakeValidCloths(_modelRoot);
            var managed = MagicaClothRuntimeActivator.CollectManagedBones(_modelRoot);
            managedCount = managed.Count;
            var springForClaim = _modelRoot.GetComponent<SimpleSpringBonePhysics>();
            if (springForClaim != null)
                springForClaim.SetMagicaManagedBones(managed);
        }

        var spring = _modelRoot.GetComponent<SimpleSpringBonePhysics>();
        if (spring != null)
            // Rebind changes the animation input discontinuously. Seed the
            // unclaimed Sway chains from their authored local rotations in the
            // new body pose, not from the preceding action's deformed result.
            // Magica-owned chains have already been pruned from this fallback.
            spring.ResetSimulation(true);
        Debug.Log($"[CharLoader] Physics wake after animation: magicaValid={validMagica}, managedBones={managedCount}, springSegments={(spring != null ? spring.SegmentCount : 0)}");
    }

    void CaptureAndAttachHairAcceHelpers()
    {
        PreserveHairAcceHelperHierarchy();
    }

    void AttachStoredHairAcceHelpers()
    {
        PreserveHairAcceHelperHierarchy();
    }

    void PreserveHairAcceHelperHierarchy()
    {
        if (_hairAcceHelperRoots.Count == 0) return;
        _hairAcceHelperRoots.RemoveAll(t => t == null);
        if (EnablePartBindingLogs)
            Debug.Log($"[CharLoader] Preserved {_hairAcceHelperRoots.Count} Hair helper roots at original prefab parents");
    }

    void DetachHairAcceHelpersToHair()
    {
        PreserveHairAcceHelperHierarchy();
    }

    Transform FindRuntimeAcceBone()
    {
        if (_boneMap.TryGetValue("acce", out var exact) && exact != null)
            return exact;
        foreach (var pair in _boneMap)
            if (pair.Value != null && pair.Key.Equals("acce", System.StringComparison.OrdinalIgnoreCase))
                return pair.Value;
        if (_boneMap.TryGetValue("acce_boneGp", out var group) && group != null)
            return group;
        return null;
    }

    static string GetCanonicalRuntimeHairSegmentName(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(
            name,
            @"^(HAIR_.+_[A-Za-z](?:\d+|end))(?:_\d+)?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    public void LoadAccessory(string key, CharacterDatabase.BundleEntry entry)
    {
        var totalPerf = StartPerf();
        if (string.IsNullOrEmpty(key) || entry == null)
            return;

        if (EnableLoadLifecycleLogs)
            Debug.Log($"[CharLoader] LoadAccessory[{key}]: {entry.BundleName}");
        EnsureModelRoot();
        var stepPerf = StartPerf();
        ClearAccessory(key);
        LogPerf("LoadAccessory/Clear " + key, stepPerf);

        stepPerf = StartPerf();
        var prefab = LoadPrefab(entry);
        LogPerf("LoadAccessory/LoadPrefab " + entry.BundleName, stepPerf);
        if (prefab == null) return;

        RestoreCharacterProportionsForBinding();
        stepPerf = StartPerf();
        var instance = Instantiate(prefab);
        MagicaClothRuntimeActivator.NeutralizeAutoBuild(instance);
        instance.name = "Accessory_" + key;
        _accessoryInstances[key] = instance;
        _accessoryEntries[key] = entry;
        // A newly instantiated accessory may have SwayBone roots in addition
        // to Magica cloth. Force reconstruction even when it replaces an
        // accessory with the same catalog key in the debounce window.
        _lastPhysicsRebuildKey = null;
        LogPerf("LoadAccessory/Instantiate " + key, stepPerf);

        stepPerf = StartPerf();
        FixMaterials(instance);
        LogPerf("LoadAccessory/FixMaterials " + key, stepPerf);
        stepPerf = StartPerf();
        AttachAccessoryInstance(instance, entry);
        LogPerf("LoadAccessory/Attach " + key, stepPerf);
        SetRenderersVisible(instance, _accessoryVisible);
        DumpAccessorySummary(key, instance);
        ApplyGameCharacterProportions();
        QueueSpringBonePhysicsRefresh();

        LogPerf("LoadAccessory/TOTAL " + key, totalPerf);
        if (EnableLoadLifecycleLogs)
            Debug.Log($"[CharLoader] Accessory loaded: {key}");
    }

    public void LoadScene(CharacterDatabase.BundleEntry entry)
    {
        BeginSceneSelection(entry);
    }

    public System.Collections.IEnumerator EnsureLiveSceneControlsForClipAsync(string clipName)
    {
        while (IsSceneLoadPending) yield return null;
        var entry = FindLiveUnitySceneForClip(clipName);
        if (entry == null)
            yield break;

        if (_currentSceneEntry != null &&
            string.Equals(_currentSceneEntry.BundleName, entry.BundleName, System.StringComparison.OrdinalIgnoreCase) &&
            _sceneInstance != null)
        {
            LogAvailableSceneIKTargets(_sceneInstance, "already-loaded");
            yield break;
        }

        Debug.Log($"[CharLoader] Auto-loading Live scene controls for '{clipName}': {GetUnitySceneEntryName(entry) ?? entry.BundleName}");
        yield return LoadUnityScene(entry);

        if (_sceneInstance != null)
            LogAvailableSceneIKTargets(_sceneInstance, "auto-loaded");
    }

    CharacterDatabase.BundleEntry FindLiveUnitySceneForClip(string clipName)
    {
        var db = CharacterDatabase.Instance;
        if (db == null || db.AllEntries == null || string.IsNullOrWhiteSpace(clipName))
            return null;

        var normalized = NormalizeSceneClipKey(clipName);
        if (string.IsNullOrEmpty(normalized))
            return null;
        var expectedUnity = normalized + ".unity";

        CharacterDatabase.BundleEntry fallback = null;
        foreach (var entry in db.AllEntries)
        {
            if (entry == null || !IsUnitySceneEntry(entry))
                continue;
            var sceneName = GetUnitySceneEntryName(entry);
            if (string.IsNullOrEmpty(sceneName))
                continue;
            var fileName = Path.GetFileName(sceneName);
            if (string.Equals(fileName, expectedUnity, System.StringComparison.OrdinalIgnoreCase))
                return entry;
            if (fallback == null &&
                NormalizeSceneClipKey(Path.GetFileNameWithoutExtension(sceneName))
                    .Equals(normalized, System.StringComparison.OrdinalIgnoreCase))
                fallback = entry;
        }
        return fallback;
    }

    static string NormalizeSceneClipKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        value = value.Replace('\\', '/');
        var slash = value.LastIndexOf('/');
        if (slash >= 0)
            value = value.Substring(slash + 1);
        if (value.EndsWith(".anim", System.StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(".unity", System.StringComparison.OrdinalIgnoreCase))
            value = value.Substring(0, value.Length - 5);
        return value.Trim().ToLowerInvariant();
    }

    void LogAvailableSceneIKTargets(GameObject root, string reason)
    {
        if (root == null)
            return;
        var targets = root.GetComponentsInChildren<PRISM.HumanoidIKTarget>(true);
        var active = 0;
        var samples = new List<string>();
        foreach (var target in targets)
        {
            if (target == null)
                continue;
            if (target.HasAnyActiveTarget)
                active++;
            if (samples.Count < 12)
            {
                samples.Add($"{GetTransformPath(target.transform, root.transform)}:" +
                            $"LFoot={target.IsFootL}:{target.WeightFootL:0.##}," +
                            $"RFoot={target.IsFootR}:{target.WeightFootR:0.##}," +
                            $"LHand={target.IsHandL}:{target.WeightHandL:0.##}," +
                            $"RHand={target.IsHandR}:{target.WeightHandR:0.##}");
            }
        }

        Debug.Log($"[CharLoader] Scene IK targets {reason}: total={targets.Length}, active={active}, sample={string.Join(" | ", samples)}");
    }

    bool TryLoadMovieScenePreview(CharacterDatabase.BundleEntry entry)
    {
        var sceneName = GetUnitySceneEntryName(entry);
        var pngPath = FindMovieMidframePng(sceneName);
        if (string.IsNullOrEmpty(pngPath) || !File.Exists(pngPath))
        {
            LogUnitySceneIndexOnly(entry);
            return false;
        }

        var bytes = File.ReadAllBytes(pngPath);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!texture.LoadImage(bytes))
        {
            Destroy(texture);
            Debug.LogWarning($"[CharLoader] Failed to load movie preview image: {pngPath}");
            LogUnitySceneIndexOnly(entry);
            return false;
        }

        texture.name = Path.GetFileNameWithoutExtension(pngPath);
        texture.wrapMode = TextureWrapMode.Clamp;

        var preview = GameObject.CreatePrimitive(PrimitiveType.Quad);
        preview.name = "MovieScenePreview_" + Path.GetFileNameWithoutExtension(sceneName ?? entry.BundleName);
        preview.transform.SetPositionAndRotation(new Vector3(0f, 1.45f, 1.65f), Quaternion.Euler(0f, 180f, 0f));

        var aspect = texture.width > 0 && texture.height > 0 ? (float)texture.width / texture.height : 1.777f;
        var height = 2.8f;
        preview.transform.localScale = new Vector3(height * aspect, height, 1f);

        var shader = FindFirstSupportedShader("Unlit/Texture", "Universal Render Pipeline/Unlit", "Universal Render Pipeline/Lit", "Standard", "Sprites/Default");
        if (shader == null)
        {
            Destroy(preview);
            Destroy(texture);
            Debug.LogWarning("[CharLoader] No shader for movie preview material");
            LogUnitySceneIndexOnly(entry);
            return false;
        }
        var mat = new Material(shader) { name = "MovieScenePreview_Mat" };
        mat.mainTexture = texture;
        var renderer = preview.GetComponent<Renderer>();
        renderer.sharedMaterial = mat;

        ClearSceneContent();
        _sceneInstance = preview;
        _currentSceneEntry = entry;
        _movieScenePreviewTexture = texture;
        _movieScenePreviewMaterial = mat;
        SceneLoadState = PrismSceneLoadState.Preview;
        SceneLoadMessage = "已显示视频截图（不是3D场景）：" + Path.GetFileName(sceneName);

        Debug.Log($"[CharLoader] Movie scene preview loaded: {sceneName}, image={pngPath}");
        _sceneIndexOnlySelection = false;
        return true;
    }

    static string FindMovieMidframePng(string sceneName)
    {
        if (string.IsNullOrEmpty(sceneName) || !Directory.Exists(LiveVideoMidframeRoot))
            return null;

        var sceneKey = Path.GetFileNameWithoutExtension(sceneName);
        var files = Directory.GetFiles(LiveVideoMidframeRoot, "*.png", SearchOption.TopDirectoryOnly);
        string first = null;
        string monitor = null;
        string loop = null;
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            if (name.IndexOf(sceneKey, System.StringComparison.OrdinalIgnoreCase) < 0)
                continue;

            first ??= file;
            if (name.IndexOf("monitor", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                monitor ??= file;
                if (name.IndexOf("loop", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return file;
            }

            if (name.IndexOf("loop", System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                loop = file;
            }
        }

        return monitor ?? loop ?? first;
    }

    System.Collections.IEnumerator LoadUnityScene(CharacterDatabase.BundleEntry entry)
    {
        var bundle = BundleManager.Instance.LoadWithDeps(entry.BundleName);
        if (bundle == null)
        {
            Debug.LogWarning($"[CharLoader] Unity scene bundle not found: {entry.BundleName}");
            if (CharacterDatabase.HasVideoSceneMarkers(entry))
                TryLoadMovieScenePreview(entry);
            yield break;
        }

        var scenePaths = bundle.GetAllScenePaths();
        if (scenePaths == null || scenePaths.Length == 0)
        {
            Debug.LogWarning($"[CharLoader] Bundle has no Unity scene paths: {entry.BundleName}");
            if (CharacterDatabase.HasVideoSceneMarkers(entry))
                TryLoadMovieScenePreview(entry);
            yield break;
        }

        var scenePath = scenePaths[0];
        AsyncOperation op = null;
        string sceneLoadName = null;
        foreach (var candidate in GetSceneLoadCandidates(scenePath))
        {
            Debug.Log($"[CharLoader] Loading Unity scene: path={scenePath}, loadName={candidate}");
            op = SceneManager.LoadSceneAsync(candidate, LoadSceneMode.Additive);
            if (op != null)
            {
                sceneLoadName = candidate;
                break;
            }
        }

        if (op == null)
        {
            Debug.LogWarning($"[CharLoader] LoadSceneAsync returned null for all candidates: {scenePath}");
            if (CharacterDatabase.HasVideoSceneMarkers(entry))
                TryLoadMovieScenePreview(entry);
            yield break;
        }

        _activeSceneOperation = op;
        yield return op;

        var loadedScene = SceneManager.GetSceneByName(sceneLoadName);
        if (!loadedScene.IsValid())
            loadedScene = SceneManager.GetSceneByPath(scenePath);
        if (!loadedScene.IsValid() || !loadedScene.isLoaded)
        {
            Debug.LogWarning($"[CharLoader] Unity scene loaded but scene handle is invalid: {scenePath}");
            if (CharacterDatabase.HasVideoSceneMarkers(entry))
                TryLoadMovieScenePreview(entry);
            yield break;
        }

        // Do not discard the previous scene until the replacement really exists.
        var skybox = PrismStageSky.ReadSkybox(loadedScene);
        ClearSceneContent();
        _currentSceneEntry = entry;
        SceneSkyboxMaterial = skybox;
        _loadedUnityScene = loadedScene;
        _hasLoadedUnityScene = true;

        var roots = _loadedUnityScene.GetRootGameObjects();
        // Kill game cameras BEFORE materials/renderers touch URP (UICamera index spam).
        DisableSceneCamerasAndListeners(roots);
        PrismRuntimeGuard.FixAndMuteBadCameras(forceDisableUiCameras: true);
        EnsureOrbitCameraActive();
        _sceneInstance = new GameObject("Scene_" + Path.GetFileNameWithoutExtension(GetUnitySceneEntryName(entry) ?? scenePath));
        foreach (var root in roots)
        {
            if (root != null)
                root.transform.SetParent(_sceneInstance.transform, true);
        }
        roots = new[] { _sceneInstance };

        if (ShouldUseLightweightUnitySceneLoad(entry))
        {
            DisableSceneRuntimeControllers(_sceneInstance);
            DisableSceneVisualsForControlLoad(_sceneInstance);
            LogSceneControlSummary(_sceneInstance, entry, scenePath);
            SceneLoadState = PrismSceneLoadState.ControlsOnly;
            SceneLoadMessage = "已加载动作控制数据，不显示3D场景：" + Path.GetFileName(scenePath);
            Debug.Log($"[CharLoader] Unity live scene loaded in lightweight control mode: {scenePath}");
            yield break;
        }

        DisableSceneRuntimeControllers(_sceneInstance);
        ApplyMoviePreviewTextureToScene(entry, _sceneInstance);
        ForceScenePreviewMaterials(_sceneInstance);

        if (TryGetRendererBounds(roots, out var bounds, out var rendererCount, out var enabledCount, out var vertCount))
        {
            var orbit = Camera.main != null ? Camera.main.GetComponent<OrbitCamera>() : FindFirstObjectByType<OrbitCamera>();
            if (orbit != null)
            {
                EnsureOrbitCameraActive();
                orbit.FocusBounds(bounds);
            }
            AttachSceneLighting(bounds);
            Debug.Log($"[CharLoader] Unity scene bounds: renderers={enabledCount}/{rendererCount}, verts={vertCount}, center={bounds.center}, size={bounds.size}");
        }
        else
        {
            Debug.LogWarning($"[CharLoader] Unity scene has no renderers: {scenePath}");
        }

        /*
         * Live scenes can contain thousands of renderers plus CRI movie screen materials.
         * Full material migration here makes each click stall badly, so leave original
         * scene materials alone until a specific lightweight scene shader path is needed.
         */
        foreach (var root in roots)
        {
            DumpRendererState(root, "UNITY_SCENE");
        }

        StartCoroutine(StabilizeScenePreview(entry));
        SceneLoadState = PrismSceneLoadState.Loaded;
        SceneLoadMessage = "已加载：" + Path.GetFileName(scenePath);
        Debug.Log($"[CharLoader] Unity scene loaded: {scenePath}, roots={roots.Length}");
    }

    static bool ShouldUseLightweightUnitySceneLoad(CharacterDatabase.BundleEntry entry)
    {
        if (!LightweightLiveUnitySceneLoading)
            return false;
        // Drama/story/live scenes ship with thousands of missing game scripts.
        // Lightweight mode avoids full material migration and keeps Viewer responsive.
        var cat = CharacterDatabase.GetSceneCategory(entry);
        return string.Equals(cat, "Live", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(cat, "Stage", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(cat, "Story", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(cat, "Cut", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(cat, "Still", System.StringComparison.OrdinalIgnoreCase)
            || CharacterDatabase.HasVideoSceneMarkers(entry);
    }

    void DisableSceneVisualsForControlLoad(GameObject root)
    {
        if (root == null) return;

        var renderers = 0;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null) continue;
            renderer.enabled = false;
            renderers++;
        }

        var lights = 0;
        foreach (var light in root.GetComponentsInChildren<Light>(true))
        {
            if (light == null) continue;
            light.enabled = false;
            lights++;
        }

        var cameras = 0;
        foreach (var camera in root.GetComponentsInChildren<Camera>(true))
        {
            if (camera == null) continue;
            camera.enabled = false;
            cameras++;
        }

        var audioSources = 0;
        foreach (var audio in root.GetComponentsInChildren<AudioSource>(true))
        {
            if (audio == null) continue;
            audio.Stop();
            audio.enabled = false;
            audioSources++;
        }

        var particles = 0;
        foreach (var particle in root.GetComponentsInChildren<ParticleSystem>(true))
        {
            if (particle == null) continue;
            particle.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            particles++;
        }

        Debug.Log($"[CharLoader] Lightweight scene visuals disabled: renderers={renderers}, lights={lights}, cameras={cameras}, audio={audioSources}, particles={particles}");
    }

    void LogSceneControlSummary(GameObject root, CharacterDatabase.BundleEntry entry, string scenePath)
    {
        if (root == null) return;

        var directorComponents = root.GetComponentsInChildren<PlayableDirector>(true);
        var directors = directorComponents.Length;
        var animators = root.GetComponentsInChildren<Animator>(true).Length;
        var ikTargets = 0;
        var ikEvents = 0;
        var timelineCharacters = 0;
        var spawnCharacters = 0;
        var missingMonoBehaviours = 0;
        foreach (var behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
        {
            if (behaviour == null)
            {
                missingMonoBehaviours++;
                continue;
            }
            var fullName = behaviour.GetType().FullName;
            if (fullName == "PRISM.HumanoidIKTarget")
                ikTargets++;
            else if (fullName == "PRISM.HumanoidIKEvent")
                ikEvents++;
            else if (fullName == "PRISM.Interactions.TimelineSceneCharacter")
                timelineCharacters++;
            else if (fullName == "PRISM.Interactions.SpawnCharacter")
                spawnCharacters++;
        }

        var bodyAnimationAssets = 0;
        var bundle = BundleManager.Instance != null && entry != null
            ? BundleManager.Instance.LoadWithDeps(entry.BundleName)
            : null;
        if (bundle != null)
        {
            try
            {
                foreach (var asset in bundle.LoadAllAssets<ScriptableObject>())
                {
                    if (asset == null) continue;
                    if (asset.GetType().FullName == "PRISM.BodyAnimationAsset")
                        bodyAnimationAssets++;
                }
            }
            catch (System.Exception ex)
            {
                Debug.Log($"[CharLoader] Lightweight scene asset scan skipped: {ex.Message}");
            }
        }

        Debug.Log($"[CharLoader] Lightweight live scene controls: scene={scenePath}, directors={directors}, animators={animators}, " +
                  $"ikTargets={ikTargets}, ikEvents={ikEvents}, timelineCharacters={timelineCharacters}, " +
                  $"spawnCharacters={spawnCharacters}, bodyAnimationAssets={bodyAnimationAssets}, missingMonoBehaviours={missingMonoBehaviours}");

        LogSceneDirectors(root, directorComponents);
        LogSceneTargetLikeTransforms(root);
    }

    void LogSceneDirectors(GameObject root, PlayableDirector[] directors)
    {
        if (directors == null || directors.Length == 0)
        {
            Debug.Log("[CharLoader] Lightweight live scene directors: <none>");
            return;
        }

        for (var i = 0; i < directors.Length; i++)
        {
            var director = directors[i];
            if (director == null) continue;

            var asset = director.playableAsset;
            var assetName = asset != null ? asset.name : "<none>";
            var assetType = asset != null ? asset.GetType().FullName : "<none>";
            var outputs = asset != null ? asset.outputs.ToArray() : System.Array.Empty<PlayableBinding>();
            Debug.Log($"[CharLoader] Director[{i}] path={GetTransformPath(director.transform, root.transform)}, " +
                      $"asset={assetName}, type={assetType}, duration={director.duration:F3}, outputs={outputs.Length}");

            var limit = Mathf.Min(outputs.Length, 40);
            for (var j = 0; j < limit; j++)
            {
                var output = outputs[j];
                Object binding = null;
                try
                {
                    binding = director.GetGenericBinding(output.sourceObject);
                }
                catch
                {
                    // Some streamed timeline outputs can throw if their source
                    // object references a stripped script.  Keep diagnostics going.
                }

                var boundName = binding != null ? binding.name : "<null>";
                var boundType = binding != null ? binding.GetType().FullName : "<null>";
                Debug.Log($"[CharLoader]   output[{j}] stream={output.streamName}, source={output.sourceObject}, " +
                          $"binding={boundName} ({boundType})");
            }

            if (outputs.Length > limit)
                Debug.Log($"[CharLoader]   ... {outputs.Length - limit} more director outputs omitted");
        }
    }

    void LogSceneTargetLikeTransforms(GameObject root)
    {
        if (root == null) return;

        var matches = root.GetComponentsInChildren<Transform>(true)
            .Where(t => t != null && IsTargetLikeName(t.name))
            .Take(80)
            .Select(t => GetTransformPath(t, root.transform))
            .ToArray();

        Debug.Log($"[CharLoader] Lightweight target-like transforms ({matches.Length} shown): " +
                  (matches.Length > 0 ? string.Join(" | ", matches) : "<none>"));
    }

    static bool IsTargetLikeName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        var lower = name.ToLowerInvariant();
        return lower.Contains("ik") ||
               lower.Contains("target") ||
               lower.Contains("foot") ||
               lower.Contains("hand") ||
               lower.Contains("toe") ||
               lower.Contains("lookat") ||
               lower.Contains("eye");
    }

    System.Collections.IEnumerator StabilizeScenePreview(CharacterDatabase.BundleEntry entry)
    {
        for (int i = 0; i < 12; i++)
        {
            yield return new WaitForEndOfFrame();
            if (_sceneInstance == null || _currentSceneEntry != entry)
                yield break;

            EnsureScenePreviewRootHasRenderers();
            DisableSceneRuntimeControllers(_sceneInstance);
            RemoveScenePreviewLabels(_sceneInstance);
            ApplyMoviePreviewTextureToScene(entry, _sceneInstance);
            ForceScenePreviewMaterials(_sceneInstance);
            EnsureOrbitCameraActive();

            if (SceneLighting == null &&
                TryGetRendererBounds(new[] { _sceneInstance }, out var bounds, out _, out _, out _))
                AttachSceneLighting(bounds);
        }

        DumpLargestSceneRenderers(_sceneInstance, 32);
        Debug.Log("[CharLoader] Scene preview stabilization complete");
    }

    bool EnsureScenePreviewRootHasRenderers()
    {
        if (_sceneIndexOnlySelection)
            return false;

        if (_sceneInstance != null && _sceneInstance.GetComponentsInChildren<Renderer>(true).Length > 0)
            return true;

        var beforeRoot = _sceneInstance;
        var rebuilt = GetSceneExportRoot();
        var count = rebuilt != null ? rebuilt.GetComponentsInChildren<Renderer>(true).Length : 0;
        if (count > 0)
        {
            _sceneInstance = rebuilt;
            Debug.Log($"[CharLoader] Rebuilt empty scene preview root: before={beforeRoot}, renderers={count}");
            return true;
        }

        Debug.LogWarning($"[CharLoader] Scene preview root is empty and rebuild found no renderers. root={_sceneInstance}, loadedScene={_loadedUnityScene.name}, loaded={_hasLoadedUnityScene}");
        return false;
    }

    void AttachSceneLighting(Bounds bounds)
    {
        if (_sceneInstance == null || SceneLighting != null) return;
        SceneLighting = new PrismSceneLighting(_sceneInstance, bounds);
        Debug.Log("[CharLoader] Scene lighting source initialized; authored directional=" +
                  (SceneLighting.AuthoredKey != null ? SceneLighting.AuthoredKey.name : "(none)"));
        FindFirstObjectByType<ViewerUI>()?.RefreshSceneLighting();
    }

    void DisableSceneRuntimeControllers(GameObject root, bool modelOnly = false)
    {
        if (root == null) return;

        int directors = 0;
        int animators = 0;
        int behaviours = 0;
        foreach (var director in root.GetComponentsInChildren<PlayableDirector>(true))
        {
            if (director == null) continue;
            director.Stop();
            director.enabled = false;
            directors++;
        }

        foreach (var animator in root.GetComponentsInChildren<Animator>(true))
        {
            if (animator == null) continue;
            animator.enabled = false;
            animators++;
        }

        foreach (var behaviour in root.GetComponentsInChildren<Behaviour>(true))
        {
            if (behaviour == null || !modelOnly &&
                (behaviour is Light ||
                behaviour is Camera ||
                behaviour is AudioListener ||
                // Authored cloth wind is a self-contained physics component,
                // not a game scene controller. Preserve its authored enabled state.
                behaviour is MagicaCloth2.MagicaWindZone))
                continue;

            var typeName = behaviour.GetType().Name;
            if (typeName == nameof(CharacterLoader) ||
                typeName == nameof(CharacterDatabase) ||
                typeName == nameof(ViewerUI) ||
                typeName == nameof(OrbitCamera))
                continue;

            behaviour.enabled = false;
            behaviours++;
        }

        if (directors > 0 || animators > 0 || behaviours > 0)
            Debug.Log($"[CharLoader] Disabled scene runtime controllers: directors={directors}, animators={animators}, behaviours={behaviours}");
    }

    static void RemoveScenePreviewLabels(GameObject root)
    {
        if (root == null) return;

        foreach (var text in root.GetComponentsInChildren<TextMesh>(true))
        {
            if (text == null) continue;
            var go = text.gameObject;
            if (go.name.IndexOf("MovieScenePreview", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.text.IndexOf("fuysos", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.text.IndexOf("monitor", System.StringComparison.OrdinalIgnoreCase) >= 0)
                Destroy(go);
        }
    }

    void ApplyMoviePreviewTextureToScene(CharacterDatabase.BundleEntry entry, GameObject sceneRoot)
    {
        if (entry == null || sceneRoot == null)
            return;

        var sceneName = GetUnitySceneEntryName(entry);
        var pngPath = FindMovieMidframePng(sceneName);
        if (string.IsNullOrEmpty(pngPath) || !File.Exists(pngPath))
        {
            if (CharacterDatabase.HasVideoSceneMarkers(entry))
                Debug.LogWarning($"[CharLoader] No decoded movie midframe found for scene: {sceneName}");
            return;
        }

        var bytes = File.ReadAllBytes(pngPath);
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!texture.LoadImage(bytes))
        {
            Destroy(texture);
            return;
        }
        texture.name = Path.GetFileNameWithoutExtension(pngPath);
        texture.wrapMode = TextureWrapMode.Clamp;

        var shader = FindSceneTextureShader();
        if (shader == null)
            return;
        int replaced = 0;
        var screenCandidates = new List<string>();
        foreach (var renderer in sceneRoot.GetComponentsInChildren<Renderer>(true))
        {
            var mats = renderer.sharedMaterials;
            if (mats == null || mats.Length == 0) continue;

            var changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var src = mats[i];
                if (!IsMovieScreenMaterial(renderer, src))
                    continue;

                var dst = IsAppliedMoviePreviewMaterial(src) && src.shader == shader
                    ? src
                    : new Material(shader) { name = StripPreviewMaterialSuffix(src != null ? src.name : renderer.name, "_PreviewMovie") + "_PreviewMovie" };
                ConfigureOpaquePreviewMaterial(dst, Color.white, texture);
                if (dst.HasProperty("_BaseMap")) dst.SetTexture("_BaseMap", texture);
                if (dst.HasProperty("_MainTex")) dst.SetTexture("_MainTex", texture);
                dst.mainTexture = texture;
                if (dst.HasProperty("_EmissionColor"))
                {
                    dst.EnableKeyword("_EMISSION");
                    dst.SetColor("_EmissionColor", Color.white * 2f);
                }
                mats[i] = dst;
                changed = true;
                if (!ReferenceEquals(src, dst))
                    replaced++;
                if (screenCandidates.Count < 8)
                    screenCandidates.Add($"{GetTransformPath(renderer.transform, sceneRoot.transform)} :: {(src != null ? src.name : "<null>")}");
            }

            if (changed)
                renderer.sharedMaterials = mats;
        }

        if (replaced > 0)
            Debug.Log($"[CharLoader] Applied movie preview texture to {replaced} material slots: {pngPath}\n{string.Join("\n", screenCandidates)}");
        else
            Debug.LogWarning($"[CharLoader] Found movie midframe but no screen material matched: {pngPath}");
    }

    static bool IsMovieScreenMaterial(Renderer renderer, Material material)
    {
        var text = "";
        if (renderer != null)
            text += renderer.name + " " + GetTransformPath(renderer.transform, null) + " ";
        if (material != null)
            text += material.name + " " + (material.shader != null ? material.shader.name : "");

        var lower = text.ToLowerInvariant();
        return lower.Contains("crimana") ||
               lower.Contains("movie") ||
               lower.Contains("monitor") ||
               lower.Contains("mana") ||
               lower.Contains("video") ||
               lower.Contains("display");
    }

    static bool IsAppliedMoviePreviewMaterial(Material material)
    {
        if (material == null) return false;

        var name = material.name ?? "";
        if (name.IndexOf("_PreviewMovie", System.StringComparison.OrdinalIgnoreCase) >= 0)
            return true;

        return false;
    }

    static string GetTransformPath(Transform transform, Transform root)
    {
        if (transform == null) return "";
        var stack = new Stack<string>();
        var current = transform;
        while (current != null && current != root)
        {
            stack.Push(current.name);
            current = current.parent;
        }
        return string.Join("/", stack);
    }

    static IEnumerable<string> GetSceneLoadCandidates(string scenePath)
    {
        if (string.IsNullOrEmpty(scenePath))
        {
            yield break;
        }

        var normalized = scenePath.Replace('\\', '/');
        var fileName = Path.GetFileName(normalized);
        var withoutExtension = Path.GetFileNameWithoutExtension(fileName);
        if (!string.IsNullOrEmpty(withoutExtension))
            yield return withoutExtension;

        if (!string.IsNullOrEmpty(fileName))
            yield return fileName;

        if (!string.IsNullOrEmpty(normalized) && !normalized.Equals(fileName, System.StringComparison.OrdinalIgnoreCase))
            yield return normalized;
    }

    static void DisableSceneCamerasAndListeners(GameObject[] roots)
    {
        if (roots == null) return;
        int cameras = 0;
        int listeners = 0;
        foreach (var root in roots)
        {
            foreach (var cam in root.GetComponentsInChildren<Camera>(true))
            {
                if (cam.GetComponent<OrbitCamera>() != null)
                    continue;

                cam.enabled = false;
                cam.tag = "Untagged";
                cam.gameObject.SetActive(false);
                cameras++;
            }

            foreach (var listener in root.GetComponentsInChildren<AudioListener>(true))
            {
                if (listener.GetComponent<OrbitCamera>() != null)
                    continue;

                listener.enabled = false;
                listeners++;
            }
        }

        if (cameras > 0 || listeners > 0)
            Debug.Log($"[CharLoader] Disabled live scene cameras/listeners: cameras={cameras}, listeners={listeners}");
        ClearAllCameraStacks();
    }

    static void EnsureOrbitCameraActive()
    {
        var orbit = Camera.main != null ? Camera.main.GetComponent<OrbitCamera>() : FindFirstObjectByType<OrbitCamera>();
        if (orbit == null)
            return;

        var camera = orbit.GetComponent<Camera>();
        if (camera != null)
        {
            camera.enabled = true;
            camera.gameObject.SetActive(true);
            camera.tag = "MainCamera";
            ClearAllCameraStacks();
        }

        var listener = orbit.GetComponent<AudioListener>();
        if (listener != null)
            listener.enabled = true;
    }

    static void ClearAllCameraStacks()
    {
        var cameras = FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        foreach (var camera in cameras)
            ClearCameraStack(camera);
    }

    static void ClearCameraStack(Camera camera)
    {
        if (camera == null) return;

        var components = camera.GetComponents<Component>();
        foreach (var component in components)
        {
            if (component == null) continue;
            var type = component.GetType();
            var prop = type.GetProperty("cameraStack");
            if (prop == null) continue;

            var stack = prop.GetValue(component, null) as System.Collections.IList;
            stack?.Clear();
        }
    }

    static bool TryGetRendererBounds(GameObject[] roots, out Bounds bounds, out int rendererCount, out int enabledCount, out int vertexCount,
        bool meshesOnly = false, bool activeOnly = false)
    {
        bounds = new Bounds(Vector3.zero, Vector3.zero);
        rendererCount = 0;
        enabledCount = 0;
        vertexCount = 0;
        bool hasBounds = false;

        if (roots == null) return false;
        foreach (var root in roots)
        {
            if (root == null) continue;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (meshesOnly && !HasSceneMesh(renderer)) continue;
                rendererCount++;
                var active = renderer.gameObject.activeInHierarchy;
                if (renderer.enabled && active)
                    enabledCount++;

                if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null)
                    vertexCount += smr.sharedMesh.vertexCount;
                else if (renderer.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
                    vertexCount += mf.sharedMesh.vertexCount;

                if (!renderer.enabled || (activeOnly && !active))
                    continue;

                if (!hasBounds)
                {
                    bounds = renderer.bounds;
                    hasBounds = true;
                }
                else
                {
                    bounds.Encapsulate(renderer.bounds);
                }
            }
        }

        return hasBounds;
    }

    static bool IsUnitySceneEntry(CharacterDatabase.BundleEntry entry)
    {
        if (entry?.containers != null)
        {
            foreach (var c in entry.containers)
                if (!string.IsNullOrEmpty(c) && c.EndsWith(".unity", System.StringComparison.OrdinalIgnoreCase))
                    return true;
        }

        if (entry?.assets != null)
        {
            foreach (var asset in entry.assets)
                if (!string.IsNullOrEmpty(asset?.name) && asset.name.EndsWith(".unity", System.StringComparison.OrdinalIgnoreCase))
                    return true;
        }

        return false;
    }

    static void LogUnitySceneIndexOnly(CharacterDatabase.BundleEntry entry)
    {
        var sceneName = GetUnitySceneEntryName(entry);
        var markers = new List<string>();
        if (entry?.assets != null)
        {
            foreach (var asset in entry.assets)
            {
                var name = asset?.name;
                if (string.IsNullOrEmpty(name)) continue;
                var lower = name.ToLowerInvariant();
                if (lower.Contains("monitor_movie") ||
                    lower.Contains("monitor_live") ||
                    lower.Contains("crimana-moviematerial") ||
                    lower.Contains("livecamera") ||
                    lower.Contains("timeline"))
                {
                    if (!markers.Contains(name))
                        markers.Add(name);
                }
            }
        }

        var markerText = markers.Count > 0 ? string.Join(", ", markers) : "none";
        var candidates = FindCandidateMovieBytes(sceneName);
        var candidateText = candidates.Count > 0 ? string.Join(", ", candidates) : "none";
        Debug.Log($"[CharLoader] Unity scene is index-only to avoid heavy live scene loading: {sceneName}, bundle={entry?.BundleName}, markers={markerText}, candidateMovies={candidateText}");
    }

    static List<string> FindCandidateMovieBytes(string sceneName)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(sceneName) || !File.Exists(LiveVideoStageCandidatePath))
            return result;

        foreach (var line in File.ReadLines(LiveVideoStageCandidatePath))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("\"Unity\""))
                continue;

            var columns = line.Split('\t');
            if (columns.Length < 4)
                continue;

            var unity = columns[0].Trim('"');
            if (!unity.Equals(sceneName, System.StringComparison.OrdinalIgnoreCase))
                continue;

            var candidateColumn = columns[3].Trim('"');
            foreach (var candidate in candidateColumn.Split(';'))
            {
                var value = candidate.Trim();
                if (string.IsNullOrEmpty(value))
                    continue;

                var colon = value.IndexOf(':');
                if (colon >= 0 && colon + 1 < value.Length)
                    value = value.Substring(colon + 1);
                if (value.EndsWith(".bytes", System.StringComparison.OrdinalIgnoreCase) || result.Count < 8)
                    result.Add(value);
                if (result.Count >= 8)
                    break;
            }
            break;
        }

        return result;
    }

    static string GetUnitySceneEntryName(CharacterDatabase.BundleEntry entry)
    {
        if (entry?.containers != null)
        {
            foreach (var c in entry.containers)
                if (!string.IsNullOrEmpty(c) && c.EndsWith(".unity", System.StringComparison.OrdinalIgnoreCase))
                    return c;
        }

        if (entry?.assets != null)
        {
            foreach (var asset in entry.assets)
                if (!string.IsNullOrEmpty(asset?.name) && asset.name.EndsWith(".unity", System.StringComparison.OrdinalIgnoreCase))
                    return asset.name;
        }

        return entry != null ? entry.file : "";
    }

    static bool IsHairAttachedAccessory(CharacterDatabase.BundleEntry entry, GameObject instance)
    {
        if (IsHeadAttachedAccessory(entry, instance)) return false;

        if (ContainsHairAccessoryToken(entry?.file)) return true;

        if (entry?.containers != null)
        {
            foreach (var c in entry.containers)
                if (ContainsHairAccessoryToken(c)) return true;
        }

        if (entry?.assets != null)
        {
            foreach (var asset in entry.assets)
                if (ContainsHairAccessoryToken(asset?.name)) return true;
        }

        if (instance != null)
        {
            foreach (var t in instance.GetComponentsInChildren<Transform>(true))
                if (ContainsHairAccessoryToken(t.name)) return true;
        }

        return false;
    }

    static bool IsHeadAttachedAccessory(CharacterDatabase.BundleEntry entry, GameObject instance)
    {
        if (IsSlotZeroAccessory(entry?.file) || ContainsHeadAccessoryToken(entry?.file))
            return true;

        if (entry?.containers != null)
        {
            foreach (var c in entry.containers)
                if (IsSlotZeroAccessory(c) || ContainsHeadAccessoryToken(c)) return true;
        }

        if (entry?.assets != null)
        {
            foreach (var asset in entry.assets)
                if (ContainsHeadAccessoryToken(asset?.name)) return true;
        }

        if (instance != null)
        {
            foreach (var t in instance.GetComponentsInChildren<Transform>(true))
                if (ContainsHeadAccessoryToken(t.name)) return true;

            if (LooksLikeHeadMountedAccessory(instance))
                return true;
        }

        return false;
    }

    void AttachAccessoryInstance(GameObject instance, CharacterDatabase.BundleEntry entry)
    {
        var headAttached = IsHeadAttachedAccessory(entry, instance);
        var hairAttached = !headAttached && IsHairAttachedAccessory(entry, instance);
        AttachAccessoryInstance(instance, hairAttached, headAttached);
    }

    void AttachAccessoryInstance(GameObject instance, bool hairAttached)
    {
        AttachAccessoryInstance(instance, hairAttached, false);
    }

    void AttachAccessoryInstance(GameObject instance, bool hairAttached, bool headAttached)
    {
        if (instance == null)
            return;

        if (headAttached)
        {
            // Original AssembleCharacter._organizeHierarchy does not pass
            // headwear through the general body-skeleton name map.  It keeps
            // geometry in model space, moves only "acce" below body Head, then
            // runs _changeAccessorySkinBone against the assembled Hair/HAIR
            // hierarchy.  Preserve that order exactly.
            RestoreDetachedAccessoryBoneRootToInstance(instance);
            ParentAccessoryGeometryToModelRoot(instance);
            AttachAccessoryBoneRootToBodyHead(instance);
            ChangeAccessorySkinBonesLikeGame(instance);
        }
        else
        {
            RestoreDetachedAccessoryBoneRootToInstance(instance);
            var targetBones = hairAttached
                ? BuildCurrentHairBoneMap()
                : null;
            AttachToSkeleton(instance,
                parentToHeadBone: false,
                reparentLocalBones: true,
                targetBoneMap: targetBones,
                targetDesc: targetBones != null ? "hair skeleton" : null,
                preserveRootLocalTransform: true,
                preserveAccessoryShadowHairBones: false);

            RestoreAccessoryOriginalBoneBindings(instance);
            // Ear/jewelry parts also own an `acce` rig. Keeping that rig under
            // the model root makes their simulated bones float beside Head.
            // Rebind ordinary body skin first, then anchor only the local acce
            // hierarchy; keep geometry, weights and bindposes in model space.
            AttachAccessoryBoneRootToBodyHead(instance);
        }

        if (EnableAccessoryAttachLogs)
        {
            var boundsText = TryCalculateRendererBounds(instance, out var bounds)
                ? $"boundsCenter={bounds.center}, boundsSize={bounds.size}"
                : "bounds=<none>";
            _detachedAccessoryBoneRoots.TryGetValue(instance, out var detachedRoot);
            Debug.Log($"[CharLoader][ACCE_ATTACH] '{instance.name}' head={headAttached}, hair={hairAttached}, geometryParent='{(instance.transform.parent != null ? instance.transform.parent.name : "<none>")}', acceParent='{(detachedRoot != null && detachedRoot.parent != null ? detachedRoot.parent.name : "<none>")}', {boundsText}");
        }
    }

    void ParentAccessoryGeometryToModelRoot(GameObject instance)
    {
        if (instance == null || _modelRoot == null)
            return;

        var localPosition = instance.transform.localPosition;
        var localRotation = instance.transform.localRotation;
        var localScale = instance.transform.localScale;
        instance.transform.SetParent(_modelRoot.transform, false);
        instance.transform.localPosition = localPosition;
        instance.transform.localRotation = localRotation;
        instance.transform.localScale = localScale;
    }

    void RestoreDetachedAccessoryBoneRootToInstance(GameObject instance)
    {
        if (instance == null ||
            !_detachedAccessoryBoneRoots.TryGetValue(instance, out var acceRoot) ||
            acceRoot == null)
            return;

        if (acceRoot.parent != instance.transform)
            acceRoot.SetParent(instance.transform, true);
    }

    void PreserveDetachedAccessoryBonesBeforeBodyReplacement()
    {
        foreach (var pair in _detachedAccessoryBoneRoots.ToArray())
        {
            var instance = pair.Key;
            var acceRoot = pair.Value;
            if (instance == null || acceRoot == null)
            {
                _detachedAccessoryBoneRoots.Remove(instance);
                _accessoryHeadRest.Remove(instance);
                continue;
            }

            if (acceRoot.parent != instance.transform)
                acceRoot.SetParent(instance.transform, true);
        }
    }

    Transform FindAccessoryBoneRoot(GameObject instance)
    {
        if (instance == null)
            return null;

        if (_detachedAccessoryBoneRoots.TryGetValue(instance, out var tracked) && tracked != null)
            return tracked;

        Transform fallback = null;
        foreach (var transform in instance.GetComponentsInChildren<Transform>(true))
        {
            if (transform == null ||
                !transform.name.Equals("acce", System.StringComparison.OrdinalIgnoreCase))
                continue;

            if (transform.parent != null &&
                transform.parent.name.Equals("acce_boneGp", System.StringComparison.OrdinalIgnoreCase))
                return transform;
            fallback ??= transform;
        }

        return fallback;
    }

    void AttachAccessoryBoneRootToBodyHead(GameObject instance)
    {
        var acceRoot = FindAccessoryBoneRoot(instance);
        var bodyHead = FindAccessoryBodyTargetBone();
        if (acceRoot == null || bodyHead == null)
        {
            if (EnablePartBindingLogs)
                Debug.LogWarning($"[CharLoader] Could not assemble accessory-local acce root: instance={instance?.name ?? "<null>"}, acce={(acceRoot != null)}, head={(bodyHead != null)}");
            return;
        }

        if (_accessoryHeadRest.TryGetValue(instance, out var rest))
        {
            acceRoot.SetParent(bodyHead, false);
            acceRoot.localPosition = rest.position;
            acceRoot.localRotation = rest.rotation;
            acceRoot.localScale = rest.scale;
        }
        else
        {
            // Preserve the authored world-space placement on first assembly,
            // then reuse that canonical Head-local binding after body swaps.
            // A newly selected accessory can arrive while an action is running.
            // Compute against the body's stored bind Head, not its animated pose.
            if (_hasBodyHeadRest)
            {
                var local = _bodyHeadRestModelToLocal * _modelRoot.transform.worldToLocalMatrix * acceRoot.localToWorldMatrix;
                acceRoot.SetParent(bodyHead, false);
                acceRoot.localPosition = local.GetColumn(3);
                acceRoot.localRotation = local.rotation;
                acceRoot.localScale = local.lossyScale;
            }
            else acceRoot.SetParent(bodyHead, true);
            _accessoryHeadRest[instance] = (acceRoot.localPosition, acceRoot.localRotation, acceRoot.localScale);
        }
        _detachedAccessoryBoneRoots[instance] = acceRoot;
    }

    void ChangeAccessorySkinBonesLikeGame(GameObject instance)
    {
        if (instance == null)
            return;

        var fromBone = FindAccessoryBoneRoot(instance);
        var toBone = FindCurrentHairSkinBoneRoot();
        if (fromBone == null || toBone == null)
        {
            Debug.LogWarning(
                $"[CharLoader] Game accessory skin-bone replacement skipped: " +
                $"instance={instance.name}, acce={(fromBone != null)}, hairHAIR={(toBone != null)}");
            return;
        }

        // AssembleCharacter._changeAccessorySkinBone obtains this array once
        // per geometry object and takes the first exact-name match in Unity's
        // hierarchy traversal order.  A name dictionary is not equivalent:
        // hairstyles contain repeated names in separate dynamic chains.
        var targetTransforms = toBone.GetComponentsInChildren<Transform>();
        var renderers = instance.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var changedRenderers = 0;
        var replacedSlots = 0;
        var unmatchedSlots = 0;

        foreach (var renderer in renderers)
        {
            if (renderer == null)
                continue;

            _partBoneSnapshots.TryGetValue(renderer, out var snapshot);
            var snapshotNames = snapshot.boneNames;
            var bones = renderer.bones;
            var changed = false;

            for (int i = 0; i < bones.Length; i++)
            {
                var source = bones[i];
                var sourceName = source != null
                    ? source.name
                    : (snapshotNames != null && i < snapshotNames.Length
                        ? snapshotNames[i]
                        : null);
                if (string.IsNullOrEmpty(sourceName) ||
                    sourceName.StartsWith("acce_", System.StringComparison.Ordinal))
                    continue;

                var targetName = sourceName.Replace("_dispose", "");
                Transform target = null;
                foreach (var candidate in targetTransforms)
                {
                    if (candidate == null || candidate == source)
                        continue;
                    if (targetName == candidate.name)
                    {
                        target = candidate;
                        break;
                    }
                }

                if (target == null)
                {
                    if (IsOriginalHairBoneName(targetName))
                        unmatchedSlots++;
                    continue;
                }

                bones[i] = target;
                changed = true;
                replacedSlots++;

                // The original function renames the replaced source object and
                // removes every marked object below the accessory "acce" root.
                // On a viewer-only hair swap source can be the outgoing Hair
                // instance, so only mark prefab-local placeholders.
                if (source != null &&
                    (source == fromBone || source.IsChildOf(fromBone)))
                    source.gameObject.name = targetName + "_dispose";
            }

            if (!changed)
                continue;

            renderer.bones = bones;
            renderer.updateWhenOffscreen = true;
            changedRenderers++;
        }

        var disposeBones = fromBone
            .GetComponentsInChildren<Transform>()
            .Where(transform =>
                transform != null &&
                transform != fromBone &&
                transform.name.Contains("_dispose"))
            .ToArray();

        foreach (var disposeBone in disposeBones)
        {
            if (disposeBone == null)
                continue;
            disposeBone.gameObject.SetActive(false);
            if (Application.isPlaying)
                Destroy(disposeBone.gameObject);
            else
                DestroyImmediate(disposeBone.gameObject);
        }

        if (EnablePartBindingLogs)
        {
            Debug.Log(
                $"[CharLoader] Game-exact accessory skin bones: instance={instance.name}, " +
                $"from={fromBone.name}, to={GetTransformPath(toBone, _modelRoot != null ? _modelRoot.transform : null)}, " +
                $"renderers={changedRenderers}/{renderers.Length}, replacedSlots={replacedSlots}, " +
                $"unmatchedHairSlots={unmatchedSlots}, disposed={disposeBones.Length}");
        }
    }

    Transform FindCurrentHairSkinBoneRoot()
    {
        if (_hairInstance == null)
            return null;

        foreach (var cloth in _hairInstance.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true))
        {
            var roots = cloth?.SerializeData?.rootBones;
            if (roots == null)
                continue;
            foreach (var root in roots)
            {
                var hairRoot = FindNamedAncestor(root, "HAIR");
                if (hairRoot != null)
                    return hairRoot;
            }
        }

        foreach (var renderer in _hairInstance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            foreach (var bone in renderer.bones ?? System.Array.Empty<Transform>())
            {
                var hairRoot = FindNamedAncestor(bone, "HAIR");
                if (hairRoot != null)
                    return hairRoot;
            }
        }

        foreach (var transform in _hairInstance.GetComponentsInChildren<Transform>(true))
            if (transform != null &&
                transform.name.Equals("HAIR", System.StringComparison.Ordinal))
                return transform;

        return null;
    }

    static Transform FindNamedAncestor(Transform transform, string exactName)
    {
        for (var current = transform; current != null; current = current.parent)
            if (current.name.Equals(exactName, System.StringComparison.Ordinal))
                return current;
        return null;
    }

    void DisposeMappedAccessoryShadowHairBones(
        GameObject instance,
        Dictionary<string, Transform> liveHairBones)
    {
        if (instance == null || liveHairBones == null || liveHairBones.Count == 0)
            return;

        var acceRoot = FindAccessoryBoneRoot(instance);
        if (acceRoot == null)
            return;

        var renderers = instance.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var remainingLocalBones = new HashSet<Transform>();
        foreach (var renderer in renderers)
        {
            foreach (var bone in renderer.bones ?? System.Array.Empty<Transform>())
            {
                if (bone != null &&
                    bone.IsChildOf(acceRoot) &&
                    IsOriginalHairBoneName(bone.name))
                    remainingLocalBones.Add(bone);
            }
        }

        var disposeRoots = acceRoot
            .GetComponentsInChildren<Transform>(true)
            .Where(transform =>
                transform != null &&
                transform != acceRoot &&
                IsOriginalHairBoneName(transform.name) &&
                (transform.parent == acceRoot ||
                 !IsOriginalHairBoneName(transform.parent != null
                     ? transform.parent.name
                     : null)))
            .Where(root => !remainingLocalBones.Any(bone =>
                bone == root || bone.IsChildOf(root)))
            .ToArray();

        foreach (var root in disposeRoots)
        {
            // The game renames duplicate source bones to *_dispose and removes
            // them after all renderer slots point at the assembled skeleton.
            root.name += "_dispose";
            root.gameObject.SetActive(false);
            root.SetParent(null, true);
            if (Application.isPlaying)
                Destroy(root.gameObject);
            else
                DestroyImmediate(root.gameObject);
        }

        if (EnablePartBindingLogs && disposeRoots.Length > 0)
            Debug.Log($"[CharLoader] Disposed {disposeRoots.Length} mapped accessory shadow HAIR roots for {instance.name}");
    }

    void FixHairFollowAccessoryRendererWeights(
        GameObject instance,
        Dictionary<string, Transform> liveHairBones)
    {
        if (instance == null || liveHairBones == null || liveHairBones.Count == 0)
            return;

        var headBone = FindAccessoryBodyTargetBone();
        var changedRenderers = 0;
        var changedVertices = 0;
        foreach (var renderer in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            // These translucent companion meshes are authored to overlay the
            // moving hair. Their remaining acce/acce_Bow utility weights would
            // otherwise leave islands following Head while adjacent vertices
            // follow HAIR_*.
            if (!IsExactAccessoryRendererTarget(renderer, "wingopacity") &&
                !IsExactAccessoryRendererTarget(renderer, "wingopacity_1"))
                continue;

            if (!FixWingopacityAccessoryWeights(
                    renderer,
                    liveHairBones,
                    headBone,
                    out var rendererChangedVertices))
                continue;

            renderer.updateWhenOffscreen = true;
            changedRenderers++;
            changedVertices += rendererChangedVertices;
        }

        if (EnablePartBindingLogs && changedRenderers > 0)
            Debug.Log($"[CharLoader] Fixed hair-follow accessory meshes: renderers={changedRenderers}, vertices={changedVertices}, instance={instance.name}");
    }

    void ForgetOrDestroyDetachedAccessoryBoneRoot(GameObject instance)
    {
        if (instance != null) _accessoryHeadRest.Remove(instance);
        if (instance == null ||
            !_detachedAccessoryBoneRoots.Remove(instance, out var acceRoot) ||
            acceRoot == null)
            return;

        // If it was restored below the prefab, destroying the prefab owns it.
        if (acceRoot == instance.transform || acceRoot.IsChildOf(instance.transform))
            return;

        if (Application.isPlaying)
            Destroy(acceRoot.gameObject);
        else
            DestroyImmediate(acceRoot.gameObject);
    }

    void ForceHeadAccessoryToHead(GameObject instance)
    {
        if (instance == null) return;
        var headBone = FindAccessoryBodyTargetBone();
        if (headBone == null) return;

        foreach (var smr in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null || smr.sharedMesh == null) continue;
            smr.sharedMesh = Object.Instantiate(smr.sharedMesh);
            smr.sharedMesh.name = smr.sharedMesh.name + "_HeadRuntime";
            ForceAccessoryRendererToHead(smr, headBone, out _);
            smr.updateWhenOffscreen = true;
        }
    }

    void RestoreAccessoryOriginalBoneBindings(GameObject instance)
    {
        if (instance == null)
            return;

        // Accessory shadow bones must target the selected Hair part's live
        // Magica roots. Do not use the body's same-name placeholders here.
        var originalHairBones = BuildCurrentHairBoneMap() ??
                                BuildOriginalHairBoneMap();
        var remappedHairBoneSlots = 0;
        var changedRenderers = 0;

        foreach (var smr in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh == null)
                continue;

            var rendererChanged = RemapAccessoryHairBoneReferences(smr, originalHairBones, out var remappedSlots);
            remappedHairBoneSlots += remappedSlots;
            if (!rendererChanged)
                continue;

            smr.updateWhenOffscreen = true;
            changedRenderers++;
        }

        if (changedRenderers > 0)
        {
            if (EnablePartBindingLogs)
                Debug.Log($"[CharLoader] Restored accessory bindings: instance={instance.name}, renderers={changedRenderers}, originalHairSlots={remappedHairBoneSlots}, original weights and bindposes preserved");
        }
    }

    void RestoreHairOriginalBoneBindings(GameObject instance)
    {
        if (instance == null)
            return;

        var originalHairBones = BuildOriginalHairBoneMap();
        var remappedHairBoneSlots = 0;
        var totalHairBoneSlots = 0;
        var changedRenderers = 0;
        var rendererCount = 0;

        foreach (var smr in instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr.sharedMesh == null)
                continue;
            rendererCount++;

            var bones = smr.bones;
            if (bones != null)
            {
                foreach (var bone in bones)
                    if (bone != null && IsOriginalHairBoneName(bone.name))
                        totalHairBoneSlots++;
            }

            var rendererChanged = RemapAccessoryHairBoneReferences(smr, originalHairBones, out var remappedSlots);
            remappedHairBoneSlots += remappedSlots;
            if (!rendererChanged)
                continue;

            smr.updateWhenOffscreen = true;
            changedRenderers++;
        }

        Debug.Log($"[CharLoader] Restored hair original bone bindings: renderers={rendererCount}, changedRenderers={changedRenderers}, remappedHairSlots={remappedHairBoneSlots}, totalHairSlots={totalHairBoneSlots}, originalHairBones={originalHairBones.Count}");
    }

    Dictionary<string, Transform> BuildOriginalHairBoneMap()
    {
        var result = new Dictionary<string, Transform>(System.StringComparer.OrdinalIgnoreCase);

        // A costume's same-named HAIR can have different authored axes. Prefer
        // the selected hairstyle's actual skin/physics rig, not the body copy.
        AddOriginalHairBonesFromRoot(_hairInstance, result);
        AddOriginalHairBonesFromRoot(_bodyInstance, result);

        foreach (var pair in _boneMap)
        {
            if (pair.Value != null && IsOriginalHairBoneName(pair.Key) && !result.ContainsKey(pair.Key))
                result.Add(pair.Key, pair.Value);
        }

        AddOriginalHairBonesFromRoot(_hairInstance, result);

        if (result.Count == 0)
            Debug.LogWarning("[CharLoader] No original HAIR/HAIR_* bones found in current Body or Hair hierarchy");

        return result;
    }

    Dictionary<string, Transform> BuildCurrentHairBoneMap()
    {
        var map = new Dictionary<string, Transform>(System.StringComparer.OrdinalIgnoreCase);
        AddMagicaDrivenHairBonesFromRoot(_hairInstance, map);
        AddOriginalHairBonesFromRoot(_hairInstance, map);
        return map.Count > 0 ? map : null;
    }

    static void AddMagicaDrivenHairBonesFromRoot(
        GameObject hairRoot,
        Dictionary<string, Transform> result)
    {
        if (hairRoot == null || result == null)
            return;

        foreach (var cloth in hairRoot.GetComponentsInChildren<MagicaCloth2.MagicaCloth>(true))
        {
            var roots = cloth?.SerializeData?.rootBones;
            if (roots == null)
                continue;

            foreach (var root in roots)
            {
                if (root == null)
                    continue;
                foreach (var bone in root.GetComponentsInChildren<Transform>(true))
                {
                    if (bone != null &&
                        IsOriginalHairBoneName(bone.name) &&
                        !result.ContainsKey(bone.name))
                        result.Add(bone.name, bone);
                }
            }
        }
    }

    static void AddOriginalHairBonesFromRoot(GameObject root, Dictionary<string, Transform> result)
    {
        if (root == null || result == null)
            return;

        foreach (var bone in root.GetComponentsInChildren<Transform>(true))
        {
            if (bone != null && bone != root.transform && IsOriginalHairBoneName(bone.name) && !result.ContainsKey(bone.name))
                result.Add(bone.name, bone);
        }
    }

    static bool RemapAccessoryHairBoneReferences(SkinnedMeshRenderer smr, Dictionary<string, Transform> originalHairBones, out int remappedSlots)
    {
        remappedSlots = 0;
        if (smr == null || originalHairBones == null || originalHairBones.Count == 0)
            return false;

        var bones = smr.bones;
        var changed = false;
        for (int i = 0; i < bones.Length; i++)
        {
            var source = bones[i];
            if (source == null || !IsOriginalHairBoneName(source.name))
                continue;
            if (!originalHairBones.TryGetValue(source.name, out var target) || target == null || target == source)
                continue;

            bones[i] = target;
            remappedSlots++;
            changed = true;
        }

        if (changed)
            smr.bones = bones;

        if (smr.rootBone != null && IsOriginalHairBoneName(smr.rootBone.name) &&
            originalHairBones.TryGetValue(smr.rootBone.name, out var targetRoot) && targetRoot != null && targetRoot != smr.rootBone)
        {
            smr.rootBone = targetRoot;
            changed = true;
        }

        return changed;
    }

    static bool ForceAccessoryRendererToHead(SkinnedMeshRenderer smr, Transform headBone, out int changedVertices)
    {
        changedVertices = 0;
        if (smr == null || smr.sharedMesh == null || headBone == null)
            return false;

        var mesh = smr.sharedMesh;
        var sourceWeights = mesh.boneWeights;
        var bones = new List<Transform>(smr.bones ?? new Transform[0]);
        var headIndex = EnsureAccessoryRendererBone(bones, headBone);
        var weightsChanged = false;
        var fixedWeights = new BoneWeight[sourceWeights.Length];

        for (int i = 0; i < sourceWeights.Length; i++)
        {
            var source = sourceWeights[i];
            var alreadyHeadOnly = source.boneIndex0 == headIndex && source.weight0 > 0.9999f &&
                                  source.weight1 <= 0.0001f && source.weight2 <= 0.0001f && source.weight3 <= 0.0001f;
            if (!alreadyHeadOnly)
            {
                weightsChanged = true;
                changedVertices++;
            }

            fixedWeights[i] = new BoneWeight
            {
                boneIndex0 = headIndex,
                weight0 = 1f
            };
        }

        var rootChanged = smr.rootBone != headBone;
        smr.bones = bones.ToArray();
        smr.rootBone = headBone;

        if (weightsChanged)
        {
            var clonedMesh = Instantiate(mesh);
            clonedMesh.name = mesh.name + "_RuntimeHeadFollow";
            clonedMesh.boneWeights = fixedWeights;
            smr.sharedMesh = clonedMesh;
        }

        return weightsChanged || rootChanged;
    }

    static bool FixWingopacityAccessoryWeights(
        SkinnedMeshRenderer smr,
        Dictionary<string, Transform> originalHairBones,
        Transform headBone,
        out int changedVertices)
    {
        const float hairSourceMinWeight = 0.25f;
        changedVertices = 0;
        if (smr == null || smr.sharedMesh == null || originalHairBones == null || originalHairBones.Count == 0)
            return false;

        var mesh = smr.sharedMesh;
        var sourceWeights = mesh.boneWeights;
        if (sourceWeights == null || sourceWeights.Length == 0)
            return false;

        var bones = new List<Transform>(smr.bones ?? new Transform[0]);
        var originalHairIndices = new HashSet<int>();
        for (int i = 0; i < bones.Count; i++)
        {
            var bone = bones[i];
            if (bone == null || !IsOriginalHairBoneName(bone.name))
                continue;
            if (originalHairBones.TryGetValue(bone.name, out var originalBone) && originalBone == bone)
                originalHairIndices.Add(i);
        }

        if (originalHairIndices.Count == 0)
            return false;

        var bindposes = mesh.bindposes != null
            ? new List<Matrix4x4>(mesh.bindposes)
            : new List<Matrix4x4>();
        var headIndex = -1;
        var fixedWeights = new BoneWeight[sourceWeights.Length];
        var changed = false;

        for (int i = 0; i < sourceWeights.Length; i++)
        {
            var influences = GetAccessoryInfluences(sourceWeights[i]);
            NormalizeAccessoryInfluences(influences);

            var utilityWeight = 0f;
            var hairSourceWeight = 0f;
            for (int j = 0; j < influences.Count; j++)
            {
                var influence = influences[j];
                if (IsWingopacityUtilityBoneIndex(bones, influence.Index))
                    utilityWeight += influence.Weight;
                else if (originalHairIndices.Contains(influence.Index))
                    hairSourceWeight += influence.Weight;
            }

            if (utilityWeight <= 0.0001f)
            {
                fixedWeights[i] = ToAccessoryBoneWeight(influences);
                continue;
            }

            if (hairSourceWeight >= hairSourceMinWeight)
            {
                var hairTargets = new List<AccessoryInfluence>();
                for (int j = 0; j < influences.Count; j++)
                {
                    var influence = influences[j];
                    if (originalHairIndices.Contains(influence.Index) && influence.Weight > 0.0001f)
                        hairTargets.Add(influence);
                }

                foreach (var target in hairTargets)
                    AddAccessoryInfluence(influences, target.Index, utilityWeight * (target.Weight / hairSourceWeight));
            }
            else if (headIndex >= 0)
            {
                AddAccessoryInfluence(influences, headIndex, utilityWeight);
            }
            else if (headBone != null)
            {
                headIndex = EnsureAccessoryRendererBone(bones, headBone);
                while (bindposes.Count < bones.Count)
                {
                    var bindBone = bones[bindposes.Count];
                    bindposes.Add(bindBone != null
                        ? bindBone.worldToLocalMatrix * smr.transform.localToWorldMatrix
                        : Matrix4x4.identity);
                }
                AddAccessoryInfluence(influences, headIndex, utilityWeight);
            }
            else
            {
                fixedWeights[i] = ToAccessoryBoneWeight(influences);
                continue;
            }

            for (int j = 0; j < influences.Count; j++)
            {
                var influence = influences[j];
                if (IsWingopacityUtilityBoneIndex(bones, influence.Index))
                    influences[j] = new AccessoryInfluence(influence.Index, 0f);
            }

            NormalizeAccessoryInfluences(influences);
            fixedWeights[i] = ToAccessoryBoneWeight(influences);
            changedVertices++;
            changed = true;
        }

        if (!changed)
            return false;

        smr.bones = bones.ToArray();
        var clonedMesh = Instantiate(mesh);
        clonedMesh.name = mesh.name + "_RuntimeOriginalHairFixed";
        clonedMesh.bindposes = bindposes.ToArray();
        clonedMesh.boneWeights = fixedWeights;
        smr.sharedMesh = clonedMesh;
        return true;
    }

    readonly struct AccessoryInfluence
    {
        public readonly int Index;
        public readonly float Weight;

        public AccessoryInfluence(int index, float weight)
        {
            Index = index;
            Weight = weight;
        }
    }

    static List<AccessoryInfluence> GetAccessoryInfluences(BoneWeight weight)
    {
        return new List<AccessoryInfluence>
        {
            new AccessoryInfluence(weight.boneIndex0, weight.weight0),
            new AccessoryInfluence(weight.boneIndex1, weight.weight1),
            new AccessoryInfluence(weight.boneIndex2, weight.weight2),
            new AccessoryInfluence(weight.boneIndex3, weight.weight3)
        };
    }

    static void AddAccessoryInfluence(List<AccessoryInfluence> influences, int targetIndex, float weight)
    {
        if (weight <= 0.0001f)
            return;

        for (int i = 0; i < influences.Count; i++)
        {
            if (influences[i].Index != targetIndex)
                continue;

            influences[i] = new AccessoryInfluence(targetIndex, influences[i].Weight + weight);
            return;
        }

        influences.Add(new AccessoryInfluence(targetIndex, weight));
    }

    static void NormalizeAccessoryInfluences(List<AccessoryInfluence> influences)
    {
        var merged = new Dictionary<int, float>();
        foreach (var influence in influences)
        {
            if (influence.Weight <= 0.0001f)
                continue;
            if (merged.TryGetValue(influence.Index, out var existing))
                merged[influence.Index] = existing + influence.Weight;
            else
                merged.Add(influence.Index, influence.Weight);
        }

        influences.Clear();
        foreach (var pair in merged)
            influences.Add(new AccessoryInfluence(pair.Key, pair.Value));

        influences.Sort((left, right) => right.Weight.CompareTo(left.Weight));
        if (influences.Count > 4)
            influences.RemoveRange(4, influences.Count - 4);

        var sum = 0f;
        foreach (var influence in influences)
            sum += influence.Weight;
        if (sum <= 0.0001f)
            return;

        for (int i = 0; i < influences.Count; i++)
            influences[i] = new AccessoryInfluence(influences[i].Index, influences[i].Weight / sum);
    }

    static BoneWeight ToAccessoryBoneWeight(List<AccessoryInfluence> influences)
    {
        NormalizeAccessoryInfluences(influences);
        var result = new BoneWeight();
        if (influences.Count > 0) { result.boneIndex0 = influences[0].Index; result.weight0 = influences[0].Weight; }
        if (influences.Count > 1) { result.boneIndex1 = influences[1].Index; result.weight1 = influences[1].Weight; }
        if (influences.Count > 2) { result.boneIndex2 = influences[2].Index; result.weight2 = influences[2].Weight; }
        if (influences.Count > 3) { result.boneIndex3 = influences[3].Index; result.weight3 = influences[3].Weight; }
        return result;
    }

    static int EnsureAccessoryRendererBone(List<Transform> bones, Transform target)
    {
        for (int i = 0; i < bones.Count; i++)
            if (bones[i] == target)
                return i;

        bones.Add(target);
        return bones.Count - 1;
    }

    static bool IsWingopacityUtilityBoneIndex(List<Transform> bones, int index)
    {
        if (index < 0 || index >= bones.Count || bones[index] == null)
            return false;

        var name = bones[index].name;
        return name.Equals("acce", System.StringComparison.OrdinalIgnoreCase) ||
               name.Equals("acce_Bow", System.StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("acce_Bow_", System.StringComparison.OrdinalIgnoreCase);
    }

    static bool IsOriginalHairBoneName(string boneName)
    {
        return !string.IsNullOrEmpty(boneName) &&
               (boneName.Equals("HAIR", System.StringComparison.OrdinalIgnoreCase) ||
                boneName.StartsWith("HAIR_", System.StringComparison.OrdinalIgnoreCase));
    }

    static bool IsExactAccessoryRendererTarget(SkinnedMeshRenderer smr, string target)
    {
        return smr != null &&
               (NormalizeAccessoryRendererTargetName(smr.name).Equals(target, System.StringComparison.OrdinalIgnoreCase) ||
                (smr.sharedMesh != null && NormalizeAccessoryRendererTargetName(smr.sharedMesh.name).Equals(target, System.StringComparison.OrdinalIgnoreCase)));
    }

    static string NormalizeAccessoryRendererTargetName(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        var normalized = value.Trim();
        var cloneIndex = normalized.IndexOf("(Clone)", System.StringComparison.OrdinalIgnoreCase);
        if (cloneIndex >= 0)
            normalized = normalized.Substring(0, cloneIndex).Trim();
        var runtimeIndex = normalized.IndexOf("_Runtime", System.StringComparison.OrdinalIgnoreCase);
        if (runtimeIndex >= 0)
            normalized = normalized.Substring(0, runtimeIndex);
        var targetedIndex = normalized.IndexOf("_Targeted", System.StringComparison.OrdinalIgnoreCase);
        if (targetedIndex >= 0)
            normalized = normalized.Substring(0, targetedIndex);
        return normalized;
    }

    Transform FindAccessoryBodyTargetBone()
    {
        string[] preferredNames =
        {
            "Head", "head", "Bip001 Head", "mixamorig:Head", "J_Head",
            "Neck", "mixamorig:Neck",
            "Spine2", "mixamorig:Spine2",
            "Spine1", "mixamorig:Spine1",
            "Spine", "mixamorig:Spine"
        };

        foreach (var name in preferredNames)
            if (_boneMap.TryGetValue(name, out var bone) && bone != null)
                return bone;

        foreach (var name in preferredNames)
            foreach (var pair in _boneMap)
                if (pair.Value != null && pair.Key.Equals(name, System.StringComparison.OrdinalIgnoreCase))
                    return pair.Value;

        return null;
    }

    void AttachAccessoryInstance(GameObject instance)
    {
        AttachAccessoryInstance(instance, null);
    }

    void ReattachHairAccessories()
    {
        foreach (var pair in _accessoryInstances)
        {
            var accessory = pair.Value;
            _accessoryEntries.TryGetValue(pair.Key, out var entry);
            if (!IsHairAttachedAccessory(entry, accessory) && !IsHeadAttachedAccessory(entry, accessory))
                continue;
            AttachAccessoryInstance(accessory, entry);
            SetRenderersVisible(accessory, _accessoryVisible);
        }
    }

    static bool IsSlotZeroAccessory(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        return System.Text.RegularExpressions.Regex.IsMatch(
            value,
            @"(^|[/\\])m_acce_0\d{4}_",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    static bool LooksLikeHeadMountedAccessory(GameObject instance)
    {
        if (instance == null || !TryCalculateRendererBounds(instance, out var bounds))
            return false;

        // PRISM character prefabs are authored around 1.4-1.6m for head-mounted
        // accessories.  Small, high accessories such as ribbons/crowns should
        // inherit the body "acce"/Head attach bone; large veil/belt prefabs keep
        // their own hair/body skinning path.
        return bounds.center.y >= 1.35f &&
               bounds.size.x <= 0.55f &&
               bounds.size.y <= 0.40f &&
               bounds.size.z <= 0.40f;
    }

    static bool TryCalculateRendererBounds(GameObject root, out Bounds bounds)
    {
        bounds = default;
        if (root == null)
            return false;

        var renderers = root.GetComponentsInChildren<Renderer>(true);
        var hasBounds = false;
        foreach (var renderer in renderers)
        {
            if (renderer == null)
                continue;

            if (!hasBounds)
            {
                bounds = renderer.bounds;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        return hasBounds;
    }

    static bool ContainsHairAccessoryToken(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        var lower = value.ToLowerInvariant();
        return lower.Contains("hairpin") ||
               lower.Contains("hairclip") ||
               lower.Contains("hairband") ||
               lower.Contains("hair_accessory");
    }

    static int EnableEmbeddedHairAccessoryHierarchy(
        GameObject hairRoot,
        CharacterDatabase.BundleEntry entry)
    {
        if (hairRoot == null || !HairEntryHasAccessoryCode(entry))
            return 0;

        var enabledRenderers = new HashSet<Renderer>();
        foreach (var marker in hairRoot.GetComponentsInChildren<Transform>(true))
        {
            if (marker == null || !LooksLikeEmbeddedHairAccessoryRoot(marker.name))
                continue;

            foreach (var renderer in marker.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer == null)
                    continue;

                // Hair prefabs commonly ship headwear below an inactive
                // headwear/headacce/acce_geoGp node. Enabling only Renderer.enabled
                // is insufficient because an inactive ancestor still suppresses it.
                var current = renderer.transform;
                while (current != null && current != hairRoot.transform)
                {
                    current.gameObject.SetActive(true);
                    current = current.parent;
                }
                renderer.enabled = true;
                enabledRenderers.Add(renderer);
            }
        }

        return enabledRenderers.Count;
    }

    static bool HairEntryHasAccessoryCode(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null)
            return false;

        bool HasCode(string value)
        {
            if (string.IsNullOrEmpty(value))
                return false;
            var match = System.Text.RegularExpressions.Regex.Match(
                value,
                @"m_hair_\d+_\d+_(\d+)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return match.Success &&
                   match.Groups[1].Value.TrimStart('0').Length > 0;
        }

        if (entry.containers != null)
            foreach (var container in entry.containers)
                if (HasCode(container))
                    return true;

        return HasCode(entry.file);
    }

    static bool LooksLikeEmbeddedHairAccessoryRoot(string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        var lower = value.ToLowerInvariant();
        return lower == "acce_geogp" ||
               lower.Contains("headwear") ||
               lower.Contains("headacce") ||
               lower.Contains("hair_accessory") ||
               lower == "hat" ||
               lower.Contains("headband") ||
               lower.Contains("headphone");
    }

    static bool ContainsHeadAccessoryToken(string value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        var lower = value.ToLowerInvariant();
        return lower.Contains("headwear") ||
               lower.Contains("headacce");
    }

    static Dictionary<string, Transform> BuildTransformMap(GameObject root)
    {
        if (root == null) return null;
        var map = new Dictionary<string, Transform>();
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (!map.ContainsKey(t.name))
                map.Add(t.name, t);
        }
        return map.Count > 0 ? map : null;
    }

    static void DumpAccessorySummary(string key, GameObject instance)
    {
        if (instance == null) return;

        var renderers = instance.GetComponentsInChildren<Renderer>(true);
        int enabled = 0;
        int verts = 0;
        bool hasBounds = false;
        Bounds bounds = new Bounds(instance.transform.position, Vector3.zero);
        foreach (var renderer in renderers)
        {
            if (renderer.enabled) enabled++;
            if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null)
            {
                verts += smr.sharedMesh.vertexCount;
            }
            else if (renderer.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
            {
                verts += mf.sharedMesh.vertexCount;
            }

            if (!hasBounds)
            {
                bounds = renderer.bounds;
                hasBounds = true;
            }
            else
            {
                bounds.Encapsulate(renderer.bounds);
            }
        }

        if (EnablePartBindingLogs)
            Debug.Log($"[CharLoader][ACCE_SUMMARY] '{key}' active={instance.activeInHierarchy}, renderers={enabled}/{renderers.Length}, verts={verts}, boundsCenter={bounds.center}, boundsSize={bounds.size}");

        if (renderers.Length == 0 || verts == 0)
            Debug.LogWarning($"[CharLoader][ACCE_STATE] '{key}' has no visible mesh data. This slot may be metadata, hidden, or needs a different attachment rule.");
    }

    public void ClearAccessory(string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        _accessoryEntries.Remove(key);
        if (_accessoryInstances.Remove(key, out var instance) && instance != null)
        {
            ForgetOrDestroyDetachedAccessoryBoneRoot(instance);
            Destroy(instance);
            _lastPhysicsRebuildKey = null;
            QueueSpringBonePhysicsRefresh();
        }
    }

    public void ClearAccessories()
    {
        var hadAccessories = _accessoryInstances.Count > 0 ||
                             _detachedAccessoryBoneRoots.Count > 0;
        foreach (var instance in _accessoryInstances.Values)
        {
            if (instance != null)
            {
                ForgetOrDestroyDetachedAccessoryBoneRoot(instance);
                Destroy(instance);
            }
        }
        _accessoryInstances.Clear();
        _accessoryEntries.Clear();
        foreach (var orphan in _detachedAccessoryBoneRoots.Values.ToArray())
        {
            if (orphan == null)
                continue;
            if (Application.isPlaying)
                Destroy(orphan.gameObject);
            else
                DestroyImmediate(orphan.gameObject);
        }
        _detachedAccessoryBoneRoots.Clear();
        _accessoryHeadRest.Clear();
        if (hadAccessories)
            _lastPhysicsRebuildKey = null;
        QueueSpringBonePhysicsRefresh();
    }

    public void ClearScene()
    {
        if (IsLivePreview) StopSosStageVideo();
        CancelSceneSelection();
        ClearSceneContent();
        SceneLoadState = PrismSceneLoadState.Idle;
        SceneLoadMessage = "场景已清除";
    }

    void ClearSceneContent(bool keepModelCharacterHidden = false)
    {
        // The opening request may be waiting for its own new scene commit.
        if (ActiveOriginalStageCamera != null) ExitOriginalStageCamera();
        if (_sosStageScreen != null) StopSosStageVideo();
        StopStageVideo();
        _originalStageCamera = null;
        _sosStageScreen = null;
        if (_sceneInstance != null)
        {
            _sceneInstance.SetActive(false);
            Destroy(_sceneInstance);
        }
        _sceneInstance = null;
        IsSceneModelPreview = false;
        if (!keepModelCharacterHidden) RestoreCharacterAfterSceneModel();
        SceneSkyboxMaterial = null;
        if (SceneLighting != null)
        {
            SceneLighting = null;
            FindFirstObjectByType<ViewerUI>()?.RefreshSceneLighting();
        }
        if (_movieScenePreviewMaterial != null) Destroy(_movieScenePreviewMaterial);
        if (_movieScenePreviewTexture != null) Destroy(_movieScenePreviewTexture);
        _movieScenePreviewMaterial = null;
        _movieScenePreviewTexture = null;
        _currentSceneEntry = null;
        _sceneIndexOnlySelection = false;

        if (_hasLoadedUnityScene && _loadedUnityScene.IsValid() && _loadedUnityScene.isLoaded)
            SceneManager.UnloadSceneAsync(_loadedUnityScene);
        _hasLoadedUnityScene = false;
    }

    // Legacy compat 闂?loads as body
    public GameObject LoadSpecificDress(CharacterDatabase.BundleEntry entry)
    {
        LoadBody(entry);
        return _modelRoot;
    }

    public GameObject LoadCharacter(string charId)
    {
        var db = CharacterDatabase.Instance;
        var dresses = db.GetDresses(charId);
        if (dresses.Count == 0) { Debug.LogWarning($"[CharLoader] No costume for {charId}"); return null; }
        return LoadSpecificDress(dresses[0]);
    }


    static void SetRenderersVisible(GameObject root, bool visible)
    {
        if (root == null) return;
        var renderers = root.GetComponentsInChildren<Renderer>(true);
        foreach (var renderer in renderers)
            renderer.enabled = visible;
        if (EnableVerboseRendererLogs)
            Debug.Log($"[CharLoader] SetRenderersVisible '{root.name}' visible={visible}, renderers={renderers.Length}");
    }

    static void DumpRendererState(GameObject root, string tag, bool force = false)
    {
        if (!force && !EnableVerboseRendererLogs) return;
        if (root == null) return;

        var renderers = root.GetComponentsInChildren<Renderer>(true);
        Debug.Log($"[CharLoader][{tag}_STATE] root={root.name}, active={root.activeInHierarchy}, pos={root.transform.position}, scale={root.transform.lossyScale}, renderers={renderers.Length}");

        int enabledCount = 0;
        int vertexCount = 0;
        bool hasBounds = false;
        Bounds combinedBounds = new Bounds(root.transform.position, Vector3.zero);

        foreach (var renderer in renderers)
        {
            string meshName = "";
            int vertices = 0;
            Bounds bounds = renderer.bounds;
            if (renderer is SkinnedMeshRenderer smr)
            {
                meshName = smr.sharedMesh != null ? smr.sharedMesh.name : "NULL";
                vertices = smr.sharedMesh != null ? smr.sharedMesh.vertexCount : 0;
            }
            else if (renderer.TryGetComponent<MeshFilter>(out var mf))
            {
                meshName = mf.sharedMesh != null ? mf.sharedMesh.name : "NULL";
                vertices = mf.sharedMesh != null ? mf.sharedMesh.vertexCount : 0;
            }

            if (renderer.enabled) enabledCount++;
            vertexCount += vertices;
            if (!hasBounds)
            {
                combinedBounds = bounds;
                hasBounds = true;
            }
            else
            {
                combinedBounds.Encapsulate(bounds);
            }

            var mat = renderer.sharedMaterial;
            var matCount = renderer.sharedMaterials != null ? renderer.sharedMaterials.Length : 0;
            Debug.Log($"[CharLoader][{tag}_RENDER] type={renderer.GetType().Name}, go={renderer.gameObject.name}, active={renderer.gameObject.activeInHierarchy}, enabled={renderer.enabled}, mesh={meshName}, verts={vertices}, boundsCenter={bounds.center}, boundsSize={bounds.size}, matSlots={matCount}, mat={(mat ? mat.name : "NULL")}, shader={(mat && mat.shader ? mat.shader.name : "NULL")}");
        }

        Debug.Log($"[CharLoader][{tag}_SUMMARY] enabled={enabledCount}/{renderers.Length}, totalVerts={vertexCount}, boundsCenter={combinedBounds.center}, boundsSize={combinedBounds.size}");
    }
    // Internal: model root management

    
    
    void EnsureRenderersEnabled(GameObject root)
    {
        if (root == null) return;
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null) continue;
            r.enabled = true;
            r.forceRenderingOff = false;
        }
    }

    void ForceVisibleViewerMaterials(GameObject root)
    {

        if (root == null) return;
        EnsureFallbackMaterial();
        var rootName = root.name ?? "";
        var isHairRoot = ContainsIgnoreCase(rootName, "hair");
        var isHeadRoot = ContainsIgnoreCase(rootName, "head") || ContainsIgnoreCase(rootName, "face");
        var shader = isHairRoot
            ? FindFirstSupportedShader("Prism/Hair", "Prism/Toon", "Prism/ViewerUnlit", "Unlit/Texture", "Universal Render Pipeline/Unlit", "Sprites/Default")
            : isHeadRoot
                ? FindFirstSupportedShader("Prism/Face", "Prism/Toon", "Prism/ViewerUnlit", "Unlit/Texture", "Universal Render Pipeline/Unlit", "Sprites/Default")
                : FindFirstSupportedShader("Prism/Toon", "Prism/ViewerUnlit", "Unlit/Texture", "Universal Render Pipeline/Unlit", "Sprites/Default");
        if (shader == null && _fallbackMat != null)
            shader = _fallbackMat.shader;
        if (shader == null) return;

        int changed = 0, enabled = 0;
        foreach (var r in root.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null) continue;
            r.enabled = true;
            r.forceRenderingOff = false;
            enabled++;
            var mats = r.sharedMaterials;
            if (mats == null || mats.Length == 0)
            {
                r.sharedMaterial = new Material(shader) { name = "PrismViewerForced", color = new Color(0.82f, 0.78f, 0.74f, 1f) };
                changed++;
                continue;
            }
            var next = new Material[mats.Length];
            var anyChanged = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var src = mats[i];
                // Already on the chosen visible fallback: keep instance to avoid GC churn on reloads.
                if (src != null && src.shader == shader)
                {
                    if (HasUsableTexture(src, "_MainTex"))
                    {
                        next[i] = src;
                        continue;
                    }

                    var repaired = new Material(shader) { name = src.name };
                    ConfigureForcedViewerMaterial(src, repaired);
                    next[i] = repaired;
                    changed++;
                    anyChanged = true;
                    continue;
                }
                var m = new Material(shader) { name = (src != null ? src.name : "mat") + "_ViewerForced" };
                if (src != null)
                {
                    ConfigureForcedViewerMaterial(src, m);
                }
                else
                {
                    m.color = new Color(0.82f, 0.78f, 0.74f, 1f);
                }
                next[i] = m;
                changed++;
                anyChanged = true;
            }
            if (anyChanged)
                r.sharedMaterials = next;
        }
        if (changed > 0 || enabled > 0)
            Debug.Log($"[CharLoader] ForceVisibleViewerMaterials root={root.name} renderers={enabled} mats={changed} shader={shader.name}");
    }

    private void ConfigureForcedViewerMaterial(Material src, Material dst)
    {
        if (dst == null)
            return;

        var fallbackColor = new Color(0.82f, 0.78f, 0.74f, 1f);
        if (dst.HasProperty("_Color"))
            dst.SetColor("_Color", fallbackColor);
        if (dst.HasProperty("_BaseColor"))
            dst.SetColor("_BaseColor", fallbackColor);
        else
            dst.color = fallbackColor;

        if (src == null)
            return;

        var cleanName = CleanMaterialName(src.name);
        var catalogSource = LoadCatalogMaterial(cleanName);

        // Prefer the catalog/original material because already-previewed materials
        // may have lost the native dependency links. Then fall back to the current
        // slot material so repeated preview conversions still keep visible textures.
        ApplyForcedViewerMaterialSource(catalogSource ?? src, dst);
        if (!HasUsableTexture(dst, "_MainTex") && catalogSource != null && catalogSource != src)
            ApplyForcedViewerMaterialSource(src, dst);

        TryApplyPrecompiledMaterialTextures(catalogSource ?? src, dst);
        TryApplyExactCatalogMainTexture(catalogSource ?? src, dst);
        if (!HasUsableTexture(dst, "_MainTex") && catalogSource != null && catalogSource != src)
        {
            TryApplyPrecompiledMaterialTextures(src, dst);
            TryApplyExactCatalogMainTexture(src, dst);
        }

        if (HasUsableTexture(dst, "_MainTex"))
        {
            // ViewerUnlit multiplies texture by _Color. Keep it white when a real
            // diffuse texture exists, otherwise clothes/face get washed out.
            if (dst.HasProperty("_Color"))
                dst.SetColor("_Color", Color.white);
            if (dst.HasProperty("_BaseColor"))
                dst.SetColor("_BaseColor", Color.white);
            else
                dst.color = Color.white;
        }
        else if (dst.HasProperty("_Color") && TryPickForcedViewerColor(catalogSource ?? src, out var color))
        {
            dst.SetColor("_Color", color);
            if (dst.HasProperty("_BaseColor"))
                dst.SetColor("_BaseColor", color);
        }
        else if (dst.HasProperty("_BaseColor") && TryPickForcedViewerColor(catalogSource ?? src, out var baseColor))
        {
            dst.SetColor("_BaseColor", baseColor);
        }
    }

    private void ApplyForcedViewerMaterialSource(Material src, Material dst)
    {
        if (src == null || dst == null)
            return;

        var savedTex = new Dictionary<string, Texture>();
        foreach (var prop in src.GetTexturePropertyNames())
        {
            var tex = src.GetTexture(prop);
            if (tex != null)
                savedTex[prop] = tex;
        }

        if (dst.HasProperty("_MainTex"))
        {
            if (src.HasProperty("_MainTex") && !IsPlaceholderTexture(src.GetTexture("_MainTex")))
                dst.SetTexture("_MainTex", src.GetTexture("_MainTex"));
            else if (TryPickMainTexture(src, savedTex, out _, out var picked))
                dst.SetTexture("_MainTex", picked);
            else if (src.mainTexture != null && !IsPlaceholderTexture(src.mainTexture))
                dst.mainTexture = src.mainTexture;
        }

        Vector4 mainST = src.HasProperty("_MainTex_ST") ? src.GetVector("_MainTex_ST") : new Vector4(1, 1, 0, 0);
        if (!src.HasProperty("_MainTex_ST") && src.HasProperty("_BaseMap_ST"))
            mainST = src.GetVector("_BaseMap_ST");
        if (dst.HasProperty("_MainTex_ST"))
            dst.SetVector("_MainTex_ST", mainST);
    }

    private static bool TryPickForcedViewerColor(Material src, out Color color)
    {
        color = new Color(0.82f, 0.78f, 0.74f, 1f);
        if (src == null || src.shader == null)
            return false;

        var savedColors = new Dictionary<string, Color>();
        for (int si = 0; si < src.shader.GetPropertyCount(); si++)
        {
            if (src.shader.GetPropertyType(si) == ShaderPropertyType.Color)
            {
                var propName = src.shader.GetPropertyName(si);
                savedColors[propName] = src.GetColor(propName);
            }
        }

        return TryPickFallbackBaseColor(savedColors, out _, out color);
    }

public void FrameModelForViewer(string reason = "")
    {
        EnsureModelRoot();
        if (_modelRoot == null)
        {
            Debug.LogWarning("[CharLoader] FrameModelForViewer: no model root");
            return;
        }

        // Keep model at origin for viewer orbit target.
        _modelRoot.transform.position = Vector3.zero;
        _modelRoot.transform.rotation = Quaternion.identity;
        if (_modelRoot.transform.localScale == Vector3.zero)
            _modelRoot.transform.localScale = Vector3.one;

        var roots = new System.Collections.Generic.List<GameObject>();
        if (_bodyInstance != null) roots.Add(_bodyInstance);
        if (_headInstance != null) roots.Add(_headInstance);
        if (_hairInstance != null) roots.Add(_hairInstance);
        foreach (var acc in _accessoryInstances.Values)
            if (acc != null) roots.Add(acc);
        if (roots.Count == 0)
            roots.Add(_modelRoot);

        // Inactive helpers can keep their Renderer enabled and retain large bounds.
        if (!TryGetRendererBounds(roots.ToArray(), out var bounds, out var rendererCount, out var enabledCount, out var vertCount,
                activeOnly: true) || bounds.size == Vector3.zero)
        {
            Debug.LogWarning($"[CharLoader] FrameModelForViewer({reason}): no usable renderer bounds (renderers={rendererCount})");
            return;
        }

        EnsureOrbitCameraActive();
        var orbit = Camera.main != null ? Camera.main.GetComponent<OrbitCamera>() : FindFirstObjectByType<OrbitCamera>();
        if (orbit != null)
            orbit.FocusCharacterBounds(bounds, _modelRoot.transform);

        Debug.Log(
            $"[CharLoader] Framed model ({reason}): renderers={enabledCount}/{rendererCount}, verts={vertCount}, " +
            $"center={bounds.center}, size={bounds.size}, camDist={(orbit != null ? orbit.distance : -1f)}");
    }

void EnsureModelRoot()
    {
        if (_modelRoot != null) return;
        _modelRoot = new GameObject("CharacterModel");
        _modelRoot.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
    }

    void ClearBody()
    {
        RestoreCharacterProportionsForBinding();
        _costumeFacePaintRenderers.Clear();
        _costumeFacePaintFollowers.Clear();
        MagicaClothRuntimeActivator.CancelActivation(_modelRoot);
        // Detach reparented face_boneGp from body Head before body destroy.
        RestoreHeadLocalFaceSkeletonParent(_headInstance);
        // Accessory "acce" roots are children of body Head at runtime. Restore
        // them to their owning prefab before destroying/replacing the body.
        PreserveDetachedAccessoryBonesBeforeBodyReplacement();
        
        _lastPhysicsRebuildKey = null;
// 闂侀潻璐熼崝鎴﹀绩閵忕姌鎺撴媴鐟欏嫸绱?body 闂佸憡鎸哥粙鍕濠靛﹦鐤€妞ゆ劑鍊曞?head/hair SMR 闂佹眹鍔岀€氫即顢撻崶顭戞闁绘挸瀛╅崐宕囩磼婢跺骸鐒介柍?        // Destroy 闂佸憡鑹剧€涒晛螞椤愶綆娈介柕濞炬櫓閳?Transform 闂佸憡鐟︾湁閻?fake-null闂佹寧绋戦張顒€螞閵堝應鏋栭柡鍥╁仜閺呮瑩鎮归崶顏嶅殭鐟?.name闂?        // 闂婎偄娲ら幊姗€濡磋箛娑樻嵍闁靛瀵岄崝鍐ㄢ槈閺傛鍎忓褏濞€楠炲孩绻濋崒娑樷偓宕囩磼婢舵劦鏆掔紒缁樻皑閳ь剚绋掔湁缂佹鎳樺鍫曞Ψ閵堝洩绻戦梺鍛婅壘濞寸兘鎮芥繝姘厒鐎广儱娲ㄩ幏銊ッ归敐鍫熺《闁轰降鍊濇俊?        SnapshotPartBones(_headInstance);
        SnapshotPartBones(_hairInstance);
        foreach (var accessory in _accessoryInstances.Values)
            SnapshotPartBones(accessory);

        DetachHairAcceHelpersToHair();
        DestroyPartInstance(ref _bodyInstance, "Body");
        _skeletonRoot = null;
        _hasBodyHeadRest = false;
        _boneMap.Clear();
        _avatar = null;
        _bodyBundle = null;
        _currentBodyPrefabKey = null;
        _currentBodyDressId = null;
    }

    void ClearHead()
    {
        _headBlushRenderers.Clear();
        MagicaClothRuntimeActivator.CancelActivation(_modelRoot);
        RestoreHeadLocalFaceSkeletonParent(_headInstance);
        ClearReparentedFaceBoneTracking();
        DestroyPartInstance(ref _headInstance, "Head");
        BindCostumeFacePaintToFace();
        _currentHeadPrefabKey = null;
    }

    public void PrepareCoordinatedPartReplacement()
    {
        // Called only after the complete replacement is verified in prefab cache.
        // Do not rebind the old hairstyle to the new body just to destroy it next.
        ClearAccessories();
        ClearHair();
    }

    public void PrepareCharacterReplacement()
    {
        // Only after all incoming character prefabs have been verified. Unlike
        // an outfit change, a character change replaces Head as well as Hair.
        // Do not first graft the outgoing parts into the incoming Body: their
        // detached dynamic bones would survive the subsequent part destruction.
        AnimationPlayer.Instance?.Stop();
        ClearAccessories();
        ClearHead();
        ClearHair();
        ClearBody();
    }

    void ClearHair()
    {
        MagicaClothRuntimeActivator.CancelActivation(_modelRoot);
        DetachHairAcceHelpersToHair();
        DestroyPartInstance(ref _hairInstance, "Hair");
        _currentHairPrefabKey = null;
        _hairAcceHelperRoots.Clear();
    }

    void DestroyPartInstance(ref GameObject instance, string label)
    {
        if (instance == null)
            return;

        var doomed = instance;
        var materialPrefix = doomed.GetInstanceID() + ":";
        foreach (var key in _characterOriginalMaterials.Keys.Where(k => k.StartsWith(materialPrefix, System.StringComparison.Ordinal)).ToArray())
            _characterOriginalMaterials.Remove(key);
        instance = null;

        // Destroy() is delayed until end-of-frame in Play mode. If the old body
        // remains under CharacterModel while the new body is instantiated,
        // AvatarBuilder sees duplicate paths such as Body/MODEL_00/root/Hips.
        // Move and rename first so runtime avatar construction only sees the
        // current body/head/hair hierarchy.
        try
        {
            doomed.name = "__Destroying_" + label + "_" + doomed.GetInstanceID();
            doomed.SetActive(false);
            doomed.transform.SetParent(null, false);
        }
        catch { /* object may already be Unity fake-null */ }

        if (Application.isPlaying)
            Destroy(doomed);
        else
            DestroyImmediate(doomed);
    }
    public void Clear()
    {
        ClearAccessories();
        ClearScene();
        ClearHead();
        ClearHair();
        ClearBody();
        if (_modelRoot != null) Destroy(_modelRoot);
        _modelRoot = null;
    }

    // 闂佸啿鍘滈崑鎾绘煃閸忓浜鹃梺鍐插帨閸?Internal: prefab loading 闂佸啿鍘滈崑鎾绘煃閸忓浜鹃梺鍐插帨閸?

    
    void StorePrefabCache(string key, GameObject prefab)
    {
        if (string.IsNullOrEmpty(key) || prefab == null)
            return;
        RemoveCachedPrefab(key);
        _prefabCache.Add(key, (prefab, _prefabCacheOrder.AddLast(key)));
        if (_prefabCache.Count <= PrefabCacheMax)
            return;

        // A dictionary reuses vacated slots, so its enumeration order cannot
        // tell newly prefetched parts from older entries.
        for (var node = _prefabCacheOrder.First; node != null; node = node.Next)
        {
            var k = node.Value;
            if (string.Equals(k, _currentBodyPrefabKey, System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(k, _currentHeadPrefabKey, System.StringComparison.OrdinalIgnoreCase) ||
                string.Equals(k, _currentHairPrefabKey, System.StringComparison.OrdinalIgnoreCase))
                continue;
            RemoveCachedPrefab(k);
            break;
        }
    }

    bool TryGetCachedPrefab(string key, out GameObject prefab)
    {
        prefab = null;
        if (!_prefabCache.TryGetValue(key, out var entry) || entry.Prefab == null) return false;
        _prefabCacheOrder.Remove(entry.Usage);
        _prefabCacheOrder.AddLast(entry.Usage);
        prefab = entry.Prefab;
        return true;
    }

    void RemoveCachedPrefab(string key)
    {
        if (!_prefabCache.TryGetValue(key, out var entry)) return;
        _prefabCacheOrder.Remove(entry.Usage);
        _prefabCache.Remove(key);
    }

    GameObject LoadPrefab(CharacterDatabase.BundleEntry entry)
    {
        if (entry.containers == null || entry.containers.Count == 0)
        {
            Debug.LogWarning($"[CharLoader] No containers in entry: {entry.BundleName}");
            return null;
        }

        var container = GetPrefabContainer(entry);
        if (container == null)
        {
            Debug.LogWarning($"[CharLoader] No .prefab container in: {entry.BundleName}");
            return null;
        }

        var cacheKey = GetPrefabCacheKey(entry, container);
        if (TryGetCachedPrefab(cacheKey, out var cachedPrefab))
            return cachedPrefab;

        // Prefer already-warmed bundle; otherwise load with deps.
        AssetBundle bundle = null;
        if (BundleManager.Instance != null)
        {
            // LoadWithDeps is cached after first hit; still needed for shared mats first time.
            bundle = BundleManager.Instance.LoadWithDeps(entry.BundleName);
        }
        if (bundle == null)
        {
            Debug.LogError($"[CharLoader] Failed to load bundle: {entry.BundleName}");
            return null;
        }

        var prefab = bundle.LoadAsset<GameObject>(container);
        if (prefab == null)
        {
            // Some containers use full asset paths.
            prefab = bundle.LoadAsset<GameObject>(System.IO.Path.GetFileName(container));
        }
        if (prefab == null)
        {
            Debug.LogError($"[CharLoader] Failed to load prefab '{container}' from {entry.BundleName}");
            return null;
        }

        StorePrefabCache(cacheKey, prefab);
        return prefab;
    }

    System.Collections.IEnumerator LoadPrefabAsync(CharacterDatabase.BundleEntry entry, System.Action<GameObject> onDone)
    {
        if (entry == null || entry.containers == null || entry.containers.Count == 0)
        {
            onDone?.Invoke(null);
            yield break;
        }

        var container = GetPrefabContainer(entry);
        if (container == null)
        {
            onDone?.Invoke(null);
            yield break;
        }

        var cacheKey = GetPrefabCacheKey(entry, container);
        if (TryGetCachedPrefab(cacheKey, out var cachedPrefab))
        {
            onDone?.Invoke(cachedPrefab);
            yield break;
        }

        AssetBundle bundle = null;
        if (BundleManager.Instance != null)
            yield return BundleManager.Instance.LoadWithDepsAsync(entry.BundleName, ab => bundle = ab, spreadDeps: true);
        if (bundle == null)
        {
            onDone?.Invoke(null);
            yield break;
        }

        var req = bundle.LoadAssetAsync<GameObject>(container);
        while (req != null && !req.isDone)
            yield return null;
        var prefab = req != null ? req.asset as GameObject : null;
        if (prefab == null)
        {
            req = bundle.LoadAssetAsync<GameObject>(System.IO.Path.GetFileName(container));
            while (req != null && !req.isDone)
                yield return null;
            prefab = req != null ? req.asset as GameObject : null;
        }
        if (prefab != null)
            StorePrefabCache(cacheKey, prefab);
        onDone?.Invoke(prefab);
    }

    static string GetPrefabContainer(CharacterDatabase.BundleEntry entry)
    {
        return entry?.containers?.Find(c => !string.IsNullOrEmpty(c) &&
            c.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase));
    }

    static string GetPrefabCacheKey(CharacterDatabase.BundleEntry entry, string container = null)
    {
        if (entry == null) return string.Empty;
        container ??= GetPrefabContainer(entry) ?? string.Empty;
        return (entry.BundleName ?? string.Empty) + "|" + container;
    }

    // The game prefab contains a rigid fallback named "face" and the real
    // six-bone facial mesh named "face_close". "close" means the near/dynamic
    // mesh here, not a closed-eye expression.
    void DisableInactiveHeadExpressionMeshes(GameObject root)
    {
        if (root == null) return;
        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        SkinnedMeshRenderer expressiveFace = null;
        foreach (var smr in smrs)
        {
            if (smr == null || smr.sharedMesh == null) continue;
            var key = (smr.gameObject.name + " " + smr.sharedMesh.name).ToLowerInvariant();
            if (key.Contains("face_close") && smr.bones != null && smr.bones.Length > 1)
            {
                expressiveFace = smr;
                break;
            }
        }

        int enabled = 0, disabled = 0;
        foreach (var smr in smrs)
        {
            if (smr == null || smr.sharedMesh == null) continue;
            if (smr == expressiveFace)
            {
                smr.gameObject.SetActive(true);
                smr.enabled = true;
                smr.updateWhenOffscreen = true;
                enabled++;
            }
            else if ((expressiveFace != null && IsRigidFallbackFaceRenderer(smr)) ||
                     ShouldDisableHeadRenderer(smr))
            {
                // Keep the object because the original AnimatorController may
                // still bind to its path. Only prevent stacked rendering.
                smr.enabled = false;
                smr.gameObject.SetActive(false);
                disabled++;
            }
        }
        if ((enabled > 0 || disabled > 0) && EnablePartBindingLogs)
            Debug.Log($"[CharLoader] Selected original expressive face: enabled={enabled}, hiddenFallbacks={disabled}");
    }

    static bool ShouldDisableHeadRenderer(SkinnedMeshRenderer smr)
    {
        if (smr == null) return false;
        var rendererKey = (smr.gameObject.name + " " + (smr.sharedMesh ? smr.sharedMesh.name : "")).ToLowerInvariant();

        // face_close is the dynamic facial mesh, not an alternate.
        return rendererKey.Contains("closeeye") ||
               rendererKey.Contains("eye_close") || rendererKey.Contains("mouth_close") ||
               rendererKey.Contains("blink") || rendererKey.Contains("wink");
    }

    static bool IsRigidFallbackFaceRenderer(SkinnedMeshRenderer smr)
    {
        if (smr == null || smr.sharedMesh == null) return false;
        bool exactFaceName =
            smr.gameObject.name.Equals("face", System.StringComparison.OrdinalIgnoreCase) ||
            smr.sharedMesh.name.Equals("face", System.StringComparison.OrdinalIgnoreCase);
        return exactFaceName && (smr.bones == null || smr.bones.Length <= 1);
    }

    void EnableBaseHeadRenderers(GameObject root)
    {
        if (root == null) return;

        int enabled = 0;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || _headBlushRenderers.ContainsKey(renderer)) continue;
            if (!ShouldEnableBaseHeadRenderer(renderer)) continue;

            if (!renderer.gameObject.activeSelf)
            {
                renderer.gameObject.SetActive(true);
                enabled++;
            }
            renderer.enabled = true;
        }

        if (enabled > 0 && EnablePartBindingLogs)
            Debug.Log($"[CharLoader] Enabled {enabled} base head renderers");
    }

    static bool ShouldEnableBaseHeadRenderer(Renderer renderer)
    {
        if (renderer == null) return false;
        var key = BuildMaterialKey(renderer, renderer.sharedMaterial);

        if (key.Contains("closeeye") || key.Contains("eye_close") ||
            key.Contains("mouth_close") || key.Contains("blink") || key.Contains("wink") ||
            key.Contains("mouth_hole") || key.Contains("eye_hole") || key.Contains("holemouth") ||
            key.Contains("holeeye") || key.Contains("m_mouth_inner") || key.Contains("mouth_inner") ||
            key.Contains("maskedrigid") ||
            key.Contains("masktexture"))
            return false;

        if (renderer is SkinnedMeshRenderer smr && IsRigidFallbackFaceRenderer(smr))
            return false;

        return key.Contains(" face ") || key.Contains(" faceline ") || key.Contains("cheek") ||
               key.Contains("eyebrow") || key.Contains("eyelash") || key.Contains("m_eye") ||
               key.Contains("eyesclera") || key.Contains("eyepattern") || key.Contains("iris") ||
               key.Contains("pupil") || key.Contains("eye_l") || key.Contains("eye_r") ||
               key.Contains("mouthline") || key.Contains("teeth_tongue");
    }
    void FixHeadMaskRenderers(GameObject root)
    {
        if (root == null) return;

        // Game uses these for stencil/mask writers, not as color surfaces.
        // Leaving them enabled makes closed mouth cavity / hole meshes paint
        // in front of the face (especially under force-draw ZTest Always).
        int disabled = 0;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (!ShouldDisableHeadMaskRenderer(renderer))
                continue;

            renderer.enabled = false;
            disabled++;
            if (EnablePartBindingLogs)
                Debug.Log($"[CharLoader] Disabled head mask/cavity renderer: {renderer.gameObject.name}");
        }

        if (disabled > 0)
            Debug.Log($"[CharLoader] Disabled {disabled} head mask/cavity renderers (no color draw)");
    }

    static bool ShouldDisableHeadMaskRenderer(Renderer renderer)
    {
        if (renderer == null) return false;
        var key = BuildMaterialKey(renderer, renderer.sharedMaterial);

        return key.Contains("mouth_hole") || key.Contains("eye_hole") ||
               key.Contains("holemouth") || key.Contains("holeeye") ||
               key.Contains("m_mouth_inner") || key.Contains("mouth_inner") ||
               key.Contains("maskedrigid") || key.Contains("masktexture");
    }
    static string BuildMaterialKey(Renderer renderer, Material mat)
    {
        var meshName = "";
        if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null)
            meshName = smr.sharedMesh.name;
        else if (renderer.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
            meshName = mf.sharedMesh.name;

        return (renderer.gameObject.name + " " + meshName + " " +
                (mat != null ? mat.name : "") + " " +
                (mat != null && mat.shader != null ? mat.shader.name : "")).ToLowerInvariant();
    }

    static bool IsFaceLocalBoneName(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        var lower = name.ToLowerInvariant();
        // Do not treat bare "Head" as a face-local bone by name alone.
        // Game head prefabs have face_boneGp/Head while the body skeleton also
        // has Head; name-only remapping of that bone is what splits eye/face
        // coordinate spaces.
        return lower.Contains("eye") ||
               lower.Contains("brow") ||
               lower.Contains("mayu") ||
               lower.Contains("lash") ||
               lower.Contains("mouth") ||
               lower.Contains("lip") ||
               lower.Contains("face") ||
               lower.Contains("cheek") ||
               lower.Contains("glasses") ||
               lower.Contains("megane") ||
               lower.Contains("jaw") ||
               lower.Contains("tooth") ||
               lower.Contains("teeth") ||
               lower.Contains("tongue");
    }

    static bool ShouldPreserveWholeEyeRenderer(Renderer renderer)
    {
        return ShouldPreserveLocalFaceRenderer(renderer);
    }

    // Whole face group (skin/eyes/brows/mouthlines) stays on local face_boneGp.
    // Partial rebind of only some face SMRs is what tears face vs eyes apart.
    static bool ShouldPreserveLocalFaceRenderer(Renderer renderer)
    {
        if (renderer == null) return false;
        var key = BuildMaterialKey(renderer, renderer.sharedMaterial);
        if (key.Contains("eye_hole") || key.Contains("holeeye") ||
            key.Contains("mouth_hole") || key.Contains("holemouth") ||
            key.Contains("masktexture") || key.Contains("maskedrigid"))
            return false;

        return key.Contains(" eye") ||
               key.Contains("_eye") ||
               key.Contains("eye_") ||
               key.Contains("eyeball") ||
               key.Contains("eyesclera") ||
               key.Contains("eyepattern") ||
               key.Contains("iris") ||
               key.Contains("pupil") ||
               key.Contains("m_eye_l") ||
               key.Contains("m_eye_r") ||
               key.Contains("eyebrow") ||
               key.Contains("eyelash") ||
               key.Contains(" faceline") ||
               key.Contains("faceop") ||
               key.Contains("cheek") ||
               key.Contains("mouthline") ||
               key.Contains("teeth") ||
               key.Contains("tongue") ||
               key.Contains("m_face") ||
               key.Contains(" mouth") ||
               key.Contains("chin");
    }

    static bool UsesLocalFaceSkeleton(SkinnedMeshRenderer smr, HashSet<Transform> localFaceBones)
    {
        if (smr == null)
            return false;

        if (ShouldPreserveLocalFaceRenderer(smr))
            return true;

        if (localFaceBones == null || localFaceBones.Count == 0)
            return false;

        if (smr.rootBone != null && localFaceBones.Contains(smr.rootBone))
            return true;

        var bones = smr.bones;
        if (bones == null)
            return false;

        for (int i = 0; i < bones.Length; i++)
        {
            if (bones[i] != null && localFaceBones.Contains(bones[i]))
                return true;
        }

        return false;
    }

    static bool IsHeadLikePartRoot(GameObject root)
    {
        if (root == null) return false;
        var lower = root.name != null ? root.name.ToLowerInvariant() : "";
        return lower.Contains("head") || lower.Contains("face");
    }

    void DumpHeadRenderState(GameObject root)
    {
        if (!EnableVerboseRendererLogs) return;
        if (root == null) return;

        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            var key = BuildMaterialKey(renderer, renderer.sharedMaterial);
            if (!(key.Contains("face") || key.Contains("eye") || key.Contains("mouth") || key.Contains("brow") || key.Contains("lash") || key.Contains("hole")))
                continue;

            var mat = renderer.sharedMaterial;
            Debug.Log($"[CharLoader][HEAD_RENDER] go={renderer.gameObject.name}, active={renderer.gameObject.activeInHierarchy}, enabled={renderer.enabled}, mesh={(renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null ? smr.sharedMesh.name : "")}, mat={(mat != null ? mat.name : "NULL")}, shader={(mat != null && mat.shader != null ? mat.shader.name : "NULL")}");
        }
    }
    // Internal: SMR rebinding 闂佸啿鍘滈崑鎾绘煃閸忓浜鹃梺鍐插帨閸?

    void RecoverSmrBones(GameObject root, Dictionary<string, string[]> prefabBoneNames)
    {
        var smrs = root.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        int recovered = 0, rootFixed = 0;

        foreach (var smr in smrs)
        {
            if (smr.sharedMesh == null) continue;

            string[] savedNames = null;
            if (prefabBoneNames != null)
            {
                var key = smr.gameObject.name + "_" + (smr.sharedMesh ? smr.sharedMesh.name : "null");
                prefabBoneNames.TryGetValue(key, out savedNames);
            }

            var bones = smr.bones;
            int nullCount = 0;
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] == null)
                {
                    nullCount++;
                    if (savedNames != null && i < savedNames.Length && !string.IsNullOrEmpty(savedNames[i]))
                    {
                        if (_boneMap.TryGetValue(savedNames[i], out var foundBone))
                        {
                            bones[i] = foundBone;
                            recovered++;
                        }
                    }
                }
            }

            if (smr.rootBone == null)
            {
                Transform candidate = null;
                if (_boneMap.TryGetValue("Root", out candidate)) { }
                else if (_boneMap.TryGetValue("Hips", out candidate)) { }
                else if (bones.Length > 0 && bones[0] != null) candidate = bones[0];

                if (candidate != null)
                {
                    smr.rootBone = candidate;
                    rootFixed++;
                }
            }

            if (nullCount > 0)
            {
                smr.bones = bones;
                if (EnablePartBindingLogs)
                    Debug.LogWarning($"[CharLoader] Body SMR '{smr.gameObject.name}' had {nullCount}/{bones.Length} null bones, recovered {recovered}.");
            }
        }
        if (EnablePartBindingLogs)
            Debug.Log($"[CharLoader] Body bone recovery: {recovered} bones, {rootFixed} roots across {smrs.Length} SMRs");
    }

        // Head can be parented under the body Head bone; hair stays at model root.
    // Both parts rebind SMR bones/rootBone to the current body skeleton.
    void AttachToSkeleton(GameObject partRoot, bool parentToHeadBone = false, bool reparentLocalBones = true, bool recalcBindposes = false, Dictionary<string, Transform> targetBoneMap = null, string targetDesc = null, bool preserveRootLocalTransform = false, bool preserveRootWorldTransform = false, bool preserveAccessoryShadowHairBones = false)
    {
        if (_modelRoot == null)
        {
            partRoot.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            return;
        }

        // Resolve attach parent (model root or headwear bone).

        Transform parent = _modelRoot.transform;
        string parentDesc = "modelRoot";

        if (parentToHeadBone && _boneMap.Count > 0)
        {
            string[] headNames = { "acce", "acce_boneGp", "Head", "head", "Bip001 Head", "Head_End" };
            foreach (var hn in headNames)
            {
                if (_boneMap.TryGetValue(hn, out var headBone))
                {
                    parent = headBone;
                    parentDesc = $"'headwear attach bone {hn}'";
                    break;
                }
            }
            if (parent == _modelRoot.transform && EnablePartBindingLogs)
                Debug.LogWarning("[CharLoader] No headwear attach bone ('acce'/'Head') found, falling back to modelRoot");
        }

        var localPosition = partRoot.transform.localPosition;
        var localRotation = partRoot.transform.localRotation;
        var localScale = partRoot.transform.localScale;
        var worldPosition = partRoot.transform.position;
        var worldRotation = partRoot.transform.rotation;
        partRoot.transform.SetParent(parent, preserveRootWorldTransform);
        if (preserveRootWorldTransform)
        {
            partRoot.transform.position = worldPosition;
            partRoot.transform.rotation = worldRotation;
            partRoot.transform.localScale = localScale;
        }
        else if (preserveRootLocalTransform)
        {
            partRoot.transform.localPosition = localPosition;
            partRoot.transform.localRotation = localRotation;
            partRoot.transform.localScale = localScale;
        }
        else
        {
            partRoot.transform.localPosition = Vector3.zero;
            partRoot.transform.localRotation = Quaternion.identity;
            partRoot.transform.localScale = Vector3.one;
        }

        if (_skeletonRoot == null)
        {
            if (EnablePartBindingLogs)
                Debug.LogWarning($"[CharLoader] No skeleton 闂?'{partRoot.name}' at {parentDesc}, no bone rebind");
            return;
        }

        // Rebind SMR bones by name. Snapshot names are used after the previous body is destroyed.
        var smrs = partRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        var preserveFaceLocalBones = IsHeadLikePartRoot(partRoot);
        var preserveAccessoryLocalRig = IsAccessoryPartRoot(partRoot);
        var localHeadFaceBones = preserveFaceLocalBones ? BindHeadLocalFaceSkeletonToBodyHead(partRoot) : null;
        PrismHairRigFollower hairFollower=null;
        ISet<Transform> localHairBones=null;
        if(partRoot==_hairInstance)
        {
            hairFollower=partRoot.GetComponent<PrismHairRigFollower>();
            if(hairFollower==null)
            {
                hairFollower=partRoot.AddComponent<PrismHairRigFollower>();
                // Use actual skin references, not helper names such as
                // hair_geoGp/hair_boneGp (which also match HAIR_ ignoring case).
                var hairRoots=smrs.SelectMany(s=>s.bones).Where(t=>t!=null && t!=partRoot.transform &&
                    t.IsChildOf(partRoot.transform) && IsOriginalHairBoneName(t.name)).Distinct();
                var lightingReferences = partRoot.GetComponentsInChildren<PRISM.AngelRingController>(true)
                    .Where(controller => controller.baseObject != null).Select(controller => controller.baseObject.transform);
                hairFollower.Capture(hairRoots.SelectMany(t=>t.GetComponentsInChildren<Transform>(true)).Distinct(),
                    lightingReferences);
            }
            localHairBones=hairFollower.LocalBones;
        }
        int rebound = 0, rootRebound = 0, recovered = 0;
        foreach (var smr in smrs)
        {
            if (smr.sharedMesh == null) continue;
            if (preserveFaceLocalBones && UsesLocalFaceSkeleton(smr, localHeadFaceBones))
            {
                // Never partially rebind face/eye SMRs. Remapping only rootBone
                // "Head" onto the body Head while leaving EYE_* local is what
                // collapses pupils into the face.
                _partBoneSnapshots.Remove(smr);
                continue;
            }

                        _partBoneSnapshots.TryGetValue(smr, out var snapshot);
            var snapshotNames = snapshot.boneNames;
            var snapshotRootName = snapshot.rootBoneName;

            var bones = smr.bones;
            for (int i = 0; i < bones.Length; i++)
            {
                if (bones[i] != null)
                {
                    if(localHairBones!=null && localHairBones.Contains(bones[i]))
                        continue;
                    if (localHeadFaceBones != null && localHeadFaceBones.Contains(bones[i]))
                        continue;
                    if (preserveFaceLocalBones && IsFaceLocalBoneName(bones[i].name))
                        continue;
                    // Separate accessory prefabs own their acce_Bow/Ribbon
                    // simulation chains. Rebinding those names to duplicate
                    // bones in the body makes Magica drive the prefab-local
                    // chain while the renderer stays on a static body chain.
                    // Keep only the accessory-local dynamic rig; ordinary
                    // body bones are still rebound below. Game-style headwear
                    // also owns a prefab-local HAIR_* simulation skeleton.
                    if (preserveAccessoryLocalRig &&
                        IsLocalAccessoryRigTransform(
                            bones[i],
                            partRoot.transform,
                            includeShadowHairBones: preserveAccessoryShadowHairBones))
                        continue;

                    if (targetBoneMap != null && targetBoneMap.TryGetValue(bones[i].name, out var targetBone))
                    {
                        bones[i] = targetBone;
                        rebound++;
                    }
                    else if (_boneMap.TryGetValue(bones[i].name, out var bodyBone))
                    {
                        bones[i] = bodyBone;
                        rebound++;
                    }
                    continue;
                }

                if (snapshotNames != null && i < snapshotNames.Length
                    && !string.IsNullOrEmpty(snapshotNames[i]))
                {
                    if (preserveFaceLocalBones && IsFaceLocalBoneName(snapshotNames[i]))
                        continue;
                    if (localHeadFaceBones != null &&
                        snapshotNames[i].Equals("Head", System.StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (preserveAccessoryLocalRig &&
                        preserveAccessoryShadowHairBones &&
                        IsOriginalHairBoneName(snapshotNames[i]))
                        continue;

                    if (targetBoneMap != null && targetBoneMap.TryGetValue(snapshotNames[i], out var targetBone))
                    {
                        bones[i] = targetBone;
                        recovered++;
                    }
                    else if (_boneMap.TryGetValue(snapshotNames[i], out var bodyBone))
                    {
                        bones[i] = bodyBone;
                        recovered++;
                    }
                }
            }
            smr.bones = bones;

            if (smr.rootBone != null)
            {
                if(localHairBones!=null && localHairBones.Contains(smr.rootBone))
                {
                    // The skin and Magica/Sway must use the same hairstyle rig.
                }
                else if (preserveAccessoryLocalRig &&
                    IsLocalAccessoryRigTransform(
                        smr.rootBone,
                        partRoot.transform,
                        includeRigRoot: true,
                        includeShadowHairBones: preserveAccessoryShadowHairBones))
                {
                    // Keep the renderer in the same local rig space as its
                    // Magica/Sway components.
                }
                else if (localHeadFaceBones != null && localHeadFaceBones.Contains(smr.rootBone))
                {
                    // Keep local face_boneGp/Head. PrismFaceBoneFollower drives it.
                }
                else if (preserveFaceLocalBones && IsFaceLocalBoneName(smr.rootBone.name))
                {
                    // Keep authored local facial roots.
                }
                else if (preserveFaceLocalBones &&
                         smr.rootBone.name.Equals("Head", System.StringComparison.OrdinalIgnoreCase) &&
                         GetTransformPath(smr.rootBone, partRoot.transform).IndexOf("face_bonegp", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    // Explicit guard: face_boneGp/Head must never become body Head.
                }
                else if (targetBoneMap != null && targetBoneMap.TryGetValue(smr.rootBone.name, out var targetRootBone))
                {
                    smr.rootBone = targetRootBone;
                    rootRebound++;
                }
                else if (_boneMap.TryGetValue(smr.rootBone.name, out var bodyRootBone))
                {
                    smr.rootBone = bodyRootBone;
                    rootRebound++;
                }
            }

            _partBoneSnapshots.Remove(smr);
        }

        if (reparentLocalBones)
            FixLocalBoneHierarchy(smrs,localHairBones);
        if(hairFollower!=null)
            hairFollower.Configure(FindAccessoryBodyTargetBone(),_hasBodyHeadRest
                ?_bodyHeadRestModelToLocal*_modelRoot.transform.worldToLocalMatrix:(Matrix4x4?)null);


        // Phase 3: optional bindpose rebuild + face diagnostics.


        foreach (var smr in smrs)
        {
            if (smr.sharedMesh == null) continue;
            if (recalcBindposes)
                RecalcBindposes(smr);

            if (EnableFaceBoneDiagnostics &&
                (smr.gameObject.name.ToLower().Contains("face") || smr.sharedMesh.name.ToLower().Contains("face")))
            {
                var b = smr.bones;
                Debug.Log($"[CharLoader][DIAG] Face SMR: go={smr.gameObject.name}, mesh={smr.sharedMesh.name}, bones={b.Length}, rootBone={(smr.rootBone ? smr.rootBone.name : "NULL")}");
                Debug.Log($"[CharLoader][DIAG]   SMR world pos={smr.transform.position}, rootBone world pos={(smr.rootBone ? smr.rootBone.position.ToString() : "N/A")}");
                for (int i = 0; i < b.Length; i++)
                {
                    Debug.Log($"[CharLoader][DIAG]   bone[{i}]={b[i]?.name ?? "NULL"} worldPos={b[i]?.position.ToString() ?? "N/A"}");
                }
            }
        }

        if (EnablePartBindingLogs)
            Debug.Log($"[CharLoader] '{partRoot.name}' parented to {parentDesc}, target={targetDesc ?? "body skeleton"}, rebound {rebound} bones, recovered {recovered} from snapshot");
    }

    static bool IsAccessoryPartRoot(GameObject root)
    {
        return root != null &&
               root.name.StartsWith("Accessory_", System.StringComparison.OrdinalIgnoreCase);
    }

    static bool IsLocalAccessoryRigTransform(
        Transform transform,
        Transform accessoryRoot,
        bool includeRigRoot = false,
        bool includeShadowHairBones = false)
    {
        if (transform == null || accessoryRoot == null ||
            (transform != accessoryRoot && !transform.IsChildOf(accessoryRoot)))
            return false;

        var name = transform.name ?? "";
        if (name.Equals("acce", System.StringComparison.OrdinalIgnoreCase) ||
            name.Equals("acce_boneGp", System.StringComparison.OrdinalIgnoreCase))
            return true;

        if (includeShadowHairBones && IsOriginalHairBoneName(name))
            return true;

        return name.StartsWith("acce_", System.StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Ribbon_", System.StringComparison.OrdinalIgnoreCase);
    }

    HashSet<Transform> BindHeadLocalFaceSkeletonToBodyHead(GameObject partRoot)
    {
        if (partRoot == null || _boneMap == null || _boneMap.Count == 0)
            return null;

        if (!_boneMap.TryGetValue("Head", out var bodyHead) || bodyHead == null)
            return null;

        var localFaceHead = FindLocalFaceHeadRoot(partRoot.transform) ??
                            FindLocalFaceHeadRoot(bodyHead) ??
                            FindLocalFaceHeadRoot(_modelRoot != null ? _modelRoot.transform : null);
        if (localFaceHead == null || localFaceHead == bodyHead)
            return null;

        // Game hierarchy:
        //   body Head
        //     face_boneGp          local identity
        //       Head               authored corrective local TRS
        //         EYE_L / EYE_R...
        //
        // body Head rest rotation cancels face Head local rotation
        // (body.rot * face.localRot 鈮?identity). Keep those locals.
        //
        // IMPORTANT: original bindposes were authored against the raw head
        // prefab bone matrices. After identity-reparent the bone world
        // matrices change, so we must rebuild bindposes for local-face SMRs
        // at the new rest. Otherwise eyes/face skin to the wrong place.
        var faceBoneGroup = FindLocalFaceBoneGroupRoot(localFaceHead) ?? localFaceHead;
        var faceAnimator = FindFaceAnimator(partRoot);
        var rigRoot = faceAnimator != null
            ? faceAnimator.transform
            : FindFaceRigRoot(partRoot.transform, faceBoneGroup);
        var set = new HashSet<Transform>();
        int eyeMatFix = 0;

        try
        {
            foreach (var t in faceBoneGroup.GetComponentsInChildren<Transform>(true))
                set.Add(t);
            set.Add(faceBoneGroup);

            var oldFollower = partRoot.GetComponent<PrismFaceBoneFollower>();
            if (oldFollower != null)
                oldFollower.enabled = false;

            var rigFollower = partRoot.GetComponent<PrismFaceRigFollower>();
            if (rigFollower == null)
                rigFollower = partRoot.AddComponent<PrismFaceRigFollower>();
            rigFollower.Configure(rigRoot, localFaceHead, bodyHead);

            if (faceAnimator != null)
            {
                faceAnimator.enabled = true;
                faceAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            }

            ClearReparentedFaceBoneTracking();
        }
        catch (System.Exception ex)
        {
            Debug.LogError($"[CharLoader] Face rig follow setup failed: {ex.GetType().Name}: {ex.Message} | {ex.StackTrace}");
        }

        foreach (var smr in partRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            if (smr == null) continue;
            var key = BuildMaterialKey(smr, smr.sharedMaterial);
            bool isEye =
                key.Contains("eyesclera") || key.Contains("m_eye_l") || key.Contains("m_eye_r") ||
                key.Contains("eyeball") ||
                (smr.sharedMaterial != null && smr.sharedMaterial.shader != null &&
                 smr.sharedMaterial.shader.name.IndexOf("EyeBall", System.StringComparison.OrdinalIgnoreCase) >= 0);
            if (!isEye) continue;

            var shared = smr.sharedMaterials;
            if (shared == null) continue;
            Material[] write = null;
            for (int i = 0; i < shared.Length; i++)
            {
                var mat = shared[i];
                if (mat == null) continue;

                // Always material-instance eyes so rest IrisUV/Flip writes stick.
                if (write == null)
                    write = smr.materials;
                var inst = write[i];
                if (inst == null) continue;

                // Late-path insurance: if original EyeBall slipped through, re-bridge.
                if (inst.shader == null ||
                    inst.shader.name.IndexOf("Prism/EyeBall", System.StringComparison.OrdinalIgnoreCase) < 0)
                {
                    var prismEye = FindFirstSupportedShader("Prism/EyeBall");
                    if (prismEye != null && inst.shader != prismEye)
                    {
                        var bridged = MigrateMaterial(inst, prismEye);
                        write[i] = bridged;
                        inst = bridged;
                    }
                }

                if (inst.renderQueue < 2011)
                    inst.renderQueue = 2011;

                // Runtime rest = (0,0,0,0); live game only adds small gaze offset.
                // Marker: eye-high-alpha-mask-v1 (high pad is white*a0; do not use lum mask)
                // Reattaching a retained head on outfit change does not rerun
                // head material migration. Apply the new costume inputs here
                // against the original per-side material, not the last dress.
                if (_characterOriginalMaterials.TryGetValue(GetCharacterMaterialCacheKey(partRoot, smr, i), out var originalEye))
                    ApplyEquippedEyeInputs(inst, originalEye);
                ApplyEyeBallRestParameters(inst, inst.name, smr.sharedMesh);
                eyeMatFix++;
                Debug.Log(
                    $"[CharLoader][EyeMat] eye-high-alpha-mask-v1 {smr.name} shader={(inst.shader != null ? inst.shader.name : "null")} " +
                    $"base={GetMaterialTextureName(inst, "_BaseTex")} iris={GetMaterialTextureName(inst, "_IrisTex")} " +
                    $"high={GetMaterialTextureName(inst, "_HighLightTex")} " +
                    $"sprite={inst.GetFloat("_UseSpriteAnimation"):F0} grid={inst.GetFloat("_Columns"):F0}x{inst.GetFloat("_Rows"):F0} speed={inst.GetFloat("_Speed"):F1} " +
                    $"irisUV={(inst.HasProperty("_IrisUV") ? inst.GetVector("_IrisUV").ToString("F3") : "-")} " +
                    $"flip={(inst.HasProperty("_Flip") ? inst.GetFloat("_Flip").ToString("F2") : "-")}");
            }
            smr.updateWhenOffscreen = true;
        }

        var gp = faceBoneGroup;
        var fh = localFaceHead;
        var faceWorldRot = fh != null ? fh.rotation : Quaternion.identity;
        Debug.Log(
            $"[CharLoader] Preserved original FaceAnimation hierarchy and attached whole rig " +
            $"root='{(gp != null ? gp.name : "null")}', faceHead='{(fh != null ? fh.name : "null")}', " +
            $"rigRoot='{(rigRoot != null ? rigRoot.name : "null")}', " +
            $"controller='{(faceAnimator != null && faceAnimator.runtimeAnimatorController != null ? faceAnimator.runtimeAnimatorController.name : "null")}', " +
            $"bones={set.Count}, eyeMatFix={eyeMatFix}, " +
            $"gpLocal=({(gp != null ? gp.localPosition.x : 0):F4},{(gp != null ? gp.localPosition.y : 0):F4},{(gp != null ? gp.localPosition.z : 0):F4}) " +
            $"faceHeadLocal=({(fh != null ? fh.localPosition.x : 0):F4},{(fh != null ? fh.localPosition.y : 0):F4},{(fh != null ? fh.localPosition.z : 0):F4}) " +
            $"faceHeadLocalRot=({(fh != null ? fh.localRotation.x : 0):F4},{(fh != null ? fh.localRotation.y : 0):F4},{(fh != null ? fh.localRotation.z : 0):F4},{(fh != null ? fh.localRotation.w : 1):F4}) " +
            $"faceHeadWorld=({(fh != null ? fh.position.x : 0):F4},{(fh != null ? fh.position.y : 0):F4},{(fh != null ? fh.position.z : 0):F4}) " +
            $"faceHeadWorldRot=({faceWorldRot.x:F4},{faceWorldRot.y:F4},{faceWorldRot.z:F4},{faceWorldRot.w:F4}) " +
            $"bodyHeadWorld=({bodyHead.position.x:F4},{bodyHead.position.y:F4},{bodyHead.position.z:F4}) " +
            $"bodyHeadRot=({bodyHead.rotation.x:F4},{bodyHead.rotation.y:F4},{bodyHead.rotation.z:F4},{bodyHead.rotation.w:F4}) " +
            $"deltaWorld=({(fh != null ? (fh.position - bodyHead.position).x : 0):F4},{(fh != null ? (fh.position - bodyHead.position).y : 0):F4},{(fh != null ? (fh.position - bodyHead.position).z : 0):F4}) " +
            $"activeRenderers={CountActiveFaceRenderers(partRoot)}");
        return set;
    }

    static Animator FindFaceAnimator(GameObject headRoot)
    {
        if (headRoot == null)
            return null;

        Animator fallback = null;
        foreach (var animator in headRoot.GetComponentsInChildren<Animator>(true))
        {
            if (animator == null) continue;
            fallback ??= animator;
            var controller = animator.runtimeAnimatorController;
            if (controller == null) continue;
            if (controller.name.IndexOf("FaceAnimation", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return animator;

            foreach (var parameter in animator.parameters)
            {
                if (parameter.name.Equals("EyeLClose", System.StringComparison.Ordinal) ||
                    parameter.name.Equals("Mouth_A", System.StringComparison.Ordinal))
                    return animator;
            }
        }
        return fallback;
    }

    static Transform FindFaceRigRoot(Transform partRoot, Transform faceBoneGroup)
    {
        if (faceBoneGroup == null)
            return partRoot;
        var walk = faceBoneGroup;
        while (walk.parent != null && walk.parent != partRoot)
            walk = walk.parent;
        return walk;
    }

    static int CountActiveFaceRenderers(GameObject partRoot)
    {
        if (partRoot == null) return 0;
        int n = 0;
        foreach (var r in partRoot.GetComponentsInChildren<Renderer>(true))
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            var key = BuildMaterialKey(r, r.sharedMaterial);
            if (key.Contains("face") || key.Contains("eye") || key.Contains("brow") ||
                key.Contains("lash") || key.Contains("mouth") || key.Contains("cheek"))
                n++;
        }
        return n;
    }

    static Transform FindLocalFaceBoneGroupRoot(Transform localFaceHead)
    {
        if (localFaceHead == null)
            return null;

        var walk = localFaceHead;
        Transform best = localFaceHead;
        while (walk != null)
        {
            if (walk.name.IndexOf("face_bone", System.StringComparison.OrdinalIgnoreCase) >= 0)
                best = walk;

            var parent = walk.parent;
            if (parent == null)
                break;

            // Stop before climbing into shared body skeleton roots.
            if (parent.name.Equals("CharacterModel", System.StringComparison.OrdinalIgnoreCase) ||
                parent.name.Equals("Body", System.StringComparison.OrdinalIgnoreCase) ||
                parent.name.Equals("MODEL_00", System.StringComparison.OrdinalIgnoreCase) ||
                parent.name.Equals("root", System.StringComparison.OrdinalIgnoreCase) ||
                parent.name.Equals("Hips", System.StringComparison.OrdinalIgnoreCase) ||
                parent.name.Equals("Spine", System.StringComparison.OrdinalIgnoreCase) ||
                parent.name.Equals("Spine1", System.StringComparison.OrdinalIgnoreCase) ||
                parent.name.Equals("Spine2", System.StringComparison.OrdinalIgnoreCase) ||
                parent.name.Equals("Neck", System.StringComparison.OrdinalIgnoreCase) ||
                (parent.name.Equals("Head", System.StringComparison.OrdinalIgnoreCase) &&
                 walk.name.IndexOf("face_bone", System.StringComparison.OrdinalIgnoreCase) >= 0))
            {
                break;
            }

            walk = parent;
        }
        return best;
    }

    void RestoreHeadLocalFaceSkeletonParent(GameObject partRoot)
    {
        var rigFollower = partRoot != null ? partRoot.GetComponent<PrismFaceRigFollower>() : null;
        if (rigFollower != null)
            rigFollower.enabled = false;

        var follower = partRoot != null ? partRoot.GetComponent<PrismFaceBoneFollower>() : null;
        if (follower != null)
            follower.enabled = false;

        var reparentRoot = _reparentedFaceBoneRoot;
        if (reparentRoot == null)
            return;

        var restoreParent = _reparentedFaceBoneOriginalParent;
        if (restoreParent == null)
            restoreParent = partRoot != null ? partRoot.transform : null;
        if (restoreParent == null)
            return;

        reparentRoot.SetParent(restoreParent, true);
        // Prefer identity under the original head FBX root when the group is the
        // face_boneGp node; otherwise keep world-stayed locals.
        if (reparentRoot.name.IndexOf("face_bone", System.StringComparison.OrdinalIgnoreCase) >= 0)
        {
            reparentRoot.localPosition = Vector3.zero;
            reparentRoot.localRotation = Quaternion.identity;
            reparentRoot.localScale = Vector3.one;
        }
        if (_hasReparentedFaceBoneRestLocal)
        {
            var faceHead = FindLocalFaceHeadRoot(reparentRoot);
            if (faceHead != null)
            {
                faceHead.localPosition = _reparentedFaceBoneRestLocalPosition;
                faceHead.localRotation = _reparentedFaceBoneRestLocalRotation;
                faceHead.localScale = _reparentedFaceBoneRestLocalScale;
            }
        }

        if (_reparentedFaceBoneRoot == reparentRoot)
            _reparentedFaceBoneRoot = null;

        // Force recapture against the next body Head.
        _hasReparentedFaceGroupRestLocal = false;
    }

    void ClearReparentedFaceBoneTracking()
    {
        _reparentedFaceBoneRoot = null;
        _reparentedFaceBoneOriginalParent = null;
        _hasReparentedFaceBoneRestLocal = false;
        _reparentedFaceBoneRestLocalPosition = Vector3.zero;
        _reparentedFaceBoneRestLocalRotation = Quaternion.identity;
        _reparentedFaceBoneRestLocalScale = Vector3.one;
        _hasReparentedFaceGroupRestLocal = false;
        _reparentedFaceGroupRestLocalPosition = Vector3.zero;
        _reparentedFaceGroupRestLocalRotation = Quaternion.identity;
        _reparentedFaceGroupRestLocalScale = Vector3.one;
    }

    // Temporarily detach reparented face_boneGp so AvatarBuilder does not see a
    // second "Head" under the body skeleton.
    void DetachReparentedFaceBonesForAvatar(List<(Transform transform, Transform parent, int siblingIndex)> detached)
    {
        var reparentRoot = _reparentedFaceBoneRoot;
        if (reparentRoot == null || reparentRoot.parent == null)
            return;

        detached.Add((reparentRoot, reparentRoot.parent, reparentRoot.GetSiblingIndex()));
        reparentRoot.SetParent(null, true);
    }

    static Transform FindLocalFaceHeadRoot(Transform root)
    {
        if (root == null)
            return null;

        Transform fallback = null;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (!t.name.Equals("Head", System.StringComparison.OrdinalIgnoreCase))
                continue;

            var path = GetTransformPath(t, root).ToLowerInvariant();
            if (path.Contains("face_bonegp/head") || path.Contains("face_bonegp\\head"))
                return t;

            // face_boneGp/Head may already be reparented under body Head.
            if (t.parent != null &&
                t.parent.name.IndexOf("face_bone", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return t;

            if (fallback == null && path.Contains("face"))
                fallback = t;
        }

        return fallback;
    }

    void SetupAvatarAndPose()
    {
        if (_bodyBundle == null || _skeletonRoot == null) return;

        // Prefer a body-local / model-specific Avatar. Shared New_animAvatar is last resort
        // because Live clips (e.g. fuyoko) deform badly on the wrong human scale.
        _avatar = PickBestBodyAvatar(_bodyBundle);
        var bodyAvatarIsSharedFallback = _avatar != null &&
            _avatar.name.Equals(GameHumanoidAvatarName, System.StringComparison.OrdinalIgnoreCase);

        if (_avatar != null && !bodyAvatarIsSharedFallback)
        {
            Debug.Log($"[CharLoader] Body Avatar: {_avatar.name}, human={_avatar.isHuman}, valid={_avatar.isValid}");
        }
        else
        {
            if (bodyAvatarIsSharedFallback)
                Debug.LogWarning($"[CharLoader] Body only has shared avatar '{_avatar.name}', trying runtime humanoid avatar");
            else
                Debug.LogWarning("[CharLoader] No Avatar in body bundle");

            if (EnableRuntimeHumanoidAvatarBuild)
            {
                var humanoidHips = _skeletonRoot.GetComponentsInChildren<Transform>(true)
                    .FirstOrDefault(t => t.name.Equals("Hips", System.StringComparison.OrdinalIgnoreCase));
                var runtimeAvatar = BuildRuntimeHumanoidAvatarForCurrentBody(humanoidHips);
                if (runtimeAvatar != null)
                {
                    _avatar = runtimeAvatar;
                    Debug.Log($"[CharLoader] Runtime Avatar built: {_avatar.name}");
                }
            }
            if (_avatar == null || (bodyAvatarIsSharedFallback && !_avatar.name.EndsWith("_RuntimeAvatar", System.StringComparison.OrdinalIgnoreCase)))
            {
                // Keep body shared avatar if runtime build failed; only load external shared if none.
                if (_avatar == null)
                {
                    Debug.LogWarning("[CharLoader] Falling back to shared game Humanoid Avatar (New_animAvatar)");
                    _avatar = LoadGameHumanoidAvatar();
                }
            }
        }

        // Assign to Animator on model root
        var animator = _modelRoot.GetComponent<Animator>();
        if (animator == null)
            animator = _modelRoot.AddComponent<Animator>();

        if (_avatar != null)
        {
            animator.avatar = _avatar;
            animator.enabled = true;
            animator.Rebind();
            if (EnablePartBindingLogs)
                Debug.Log("[CharLoader] Avatar assigned");
            LogHumanoidAvatarPoseSummary(animator, _avatar);
        }

        TrySampleTPose(_modelRoot, _bodyBundle);
    }

    void ApplyNaturalPreviewPose()
    {
        if (_modelRoot == null)
            return;
        if (AnimationPlayer.Instance != null && AnimationPlayer.Instance.IsPreviewActive)
            return;

        var animator = _modelRoot.GetComponent<Animator>();
        if (animator == null || animator.avatar == null ||
            !animator.avatar.isValid || !animator.avatar.isHuman)
            return;

        // The imported character is authored in a horizontal T-pose. Do not
        // rotate the arm bones here: the old "relaxed" correction aimed both
        // arms downward and made the rest pose no longer parallel to the
        // model/world X axis. Rebind/Update has already restored the authored
        // pose; disabling the idle Animator simply keeps it from being changed
        // again until AnimationPlayer starts a real clip.
        animator.enabled = false;
        Debug.Log("[CharLoader] Preserved authored avatar T-pose; no relaxed arm correction applied");
    }

    void QueueRelaxedPreviewPoseRefresh()
    {
        if (_homeActorLoader) return;
        ApplyNaturalPreviewPose();
        if (_relaxedPoseRefreshCoroutine != null)
            StopCoroutine(_relaxedPoseRefreshCoroutine);
        _relaxedPoseRefreshCoroutine = StartCoroutine(RefreshRelaxedPreviewPoseAfterRebind());
    }

    IEnumerator RefreshRelaxedPreviewPoseAfterRebind()
    {
        // Animator.Rebind and retained Head/Hair attachment can settle on the
        // source T-pose over the following update. Keep the Animator frozen for
        // a few settled frames, but stop immediately if the user starts an
        // animation.
        for (var i = 0; i < 3; i++)
        {
            yield return null;
            if (AnimationPlayer.Instance != null && AnimationPlayer.Instance.IsPreviewActive)
                break;
            ApplyNaturalPreviewPose();
        }
        _relaxedPoseRefreshCoroutine = null;
    }

    static void ApplyRelaxedArm(
        Transform upperArm,
        Transform lowerArm,
        Transform hand,
        Vector3 shoulderCenter,
        Vector3 forward)
    {
        var outward = Vector3.ProjectOnPlane(upperArm.position - shoulderCenter, Vector3.up);
        if (outward.sqrMagnitude < 0.000001f)
            outward = upperArm.position.x < shoulderCenter.x ? Vector3.left : Vector3.right;
        outward.Normalize();

        var upperDirection = (Vector3.down + outward * 0.16f + forward * 0.04f).normalized;
        AimBoneTowardChild(upperArm, lowerArm, upperDirection);

        // A slight inward/forward elbow bend keeps the silhouette natural and
        // leaves the hands clear of wide skirts and sleeves.
        var lowerDirection = (Vector3.down - outward * 0.04f + forward * 0.10f).normalized;
        AimBoneTowardChild(lowerArm, hand, lowerDirection);
    }

    static void AimBoneTowardChild(Transform bone, Transform child, Vector3 desiredWorldDirection)
    {
        if (bone == null || child == null)
            return;
        var current = child.position - bone.position;
        if (current.sqrMagnitude < 0.000001f || desiredWorldDirection.sqrMagnitude < 0.000001f)
            return;
        bone.rotation = Quaternion.FromToRotation(current.normalized, desiredWorldDirection.normalized) * bone.rotation;
    }

    static void LogHumanoidAvatarPoseSummary(Animator animator, Avatar avatar)
    {
        if (!EnablePartBindingLogs)
            return;

        if (animator == null || avatar == null || !avatar.isValid || !avatar.isHuman)
            return;

        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        var leftUpLeg = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        var leftLeg = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        var leftFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
        var rightUpLeg = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
        var rightLeg = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
        var rightFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);

        var leftLegLen = BoneDistance(leftUpLeg, leftLeg) + BoneDistance(leftLeg, leftFoot);
        var rightLegLen = BoneDistance(rightUpLeg, rightLeg) + BoneDistance(rightLeg, rightFoot);
        var height = hips != null && head != null ? Vector3.Distance(hips.position, head.position) : 0f;

        Debug.Log($"[CharLoader] Humanoid avatar summary: avatar='{avatar.name}', " +
                  $"hips={DescribeBone(hips)}, head={DescribeBone(head)}, " +
                  $"leftFoot={DescribeBone(leftFoot)}, rightFoot={DescribeBone(rightFoot)}, " +
                  $"hipToHead={height:F3}, legLenL={leftLegLen:F3}, legLenR={rightLegLen:F3}");
    }

    static float BoneDistance(Transform a, Transform b)
    {
        return a != null && b != null ? Vector3.Distance(a.position, b.position) : 0f;
    }

    static string DescribeBone(Transform transform)
    {
        return transform != null ? $"{transform.name}@{transform.position}" : "<null>";
    }

    static Avatar PickBestBodyAvatar(AssetBundle bodyBundle)
    {
        if (bodyBundle == null)
            return null;

        Avatar[] avatars;
        try
        {
            avatars = bodyBundle.LoadAllAssets<Avatar>();
        }
        catch
        {
            return null;
        }

        if (avatars == null || avatars.Length == 0)
            return null;

        // Prefer valid humanoid avatars that are not the shared game fallback name.
        Avatar best = null;
        foreach (var avatar in avatars)
        {
            if (avatar == null || !avatar.isValid)
                continue;
            if (!avatar.isHuman)
                continue;
            if (avatar.name.Equals(GameHumanoidAvatarName, System.StringComparison.OrdinalIgnoreCase))
            {
                if (best == null)
                    best = avatar;
                continue;
            }
            return avatar;
        }

        if (best != null)
            return best;

        // Any valid avatar from the body bundle is better than none.
        return avatars.FirstOrDefault(a => a != null && a.isValid);
    }

    static Avatar LoadGameHumanoidAvatar()
    {
        var manager = BundleManager.Instance;
        if (manager == null) return null;

        var bundle = manager.LoadWithDeps(GameHumanoidAvatarBundle);
        if (bundle == null)
        {
            Debug.LogWarning($"[CharLoader] Game Avatar bundle not found: {GameHumanoidAvatarBundle}");
            return null;
        }

        var avatars = bundle.LoadAllAssets<Avatar>();
        var avatar = avatars.FirstOrDefault(a => a != null &&
            a.name.Equals(GameHumanoidAvatarName, System.StringComparison.OrdinalIgnoreCase));
        if (avatar == null)
            avatar = avatars.FirstOrDefault(a => a != null && a.isValid && a.isHuman);

        if (avatar == null || !avatar.isValid || !avatar.isHuman)
        {
            Debug.LogWarning($"[CharLoader] No valid Humanoid Avatar in game bundle {GameHumanoidAvatarBundle}");
            return null;
        }

        if (EnablePartBindingLogs)
            Debug.Log($"[CharLoader] Using game Humanoid Avatar: {avatar.name}, " +
                      $"humanBones={avatar.humanDescription.human.Length}, " +
                      $"skeletonBones={avatar.humanDescription.skeleton.Length}");
        return avatar;
    }

    Avatar BuildRuntimeHumanoidAvatarForCurrentBody(Transform hips)
    {
        if (_modelRoot == null)
            return null;

        var detached = new List<(Transform transform, Transform parent, int siblingIndex)>();
        void DetachNonBody(GameObject instance)
        {
            if (instance == null)
                return;

            var tr = instance.transform;
            if (tr == null || tr.parent != _modelRoot.transform)
                return;

            detached.Add((tr, tr.parent, tr.GetSiblingIndex()));
            tr.SetParent(null, true);
        }

        // Runtime humanoid Avatar must be built against the body skeleton only.
        // Head/hair prefabs can contain their own "Head" or face bones; if they
        // remain under CharacterModel, AvatarBuilder reports ambiguous human
        // bones and falls back to the shared Avatar, which causes bad retargeting.
        DetachNonBody(_headInstance);
        DetachNonBody(_hairInstance);
        foreach (var accessory in _accessoryInstances.Values)
            DetachNonBody(accessory);
        // face_boneGp may be under body Head and contains another "Head".
        DetachReparentedFaceBonesForAvatar(detached);

        try
        {
            return BuildRuntimeHumanoidAvatar(_modelRoot, hips);
        }
        finally
        {
            foreach (var item in detached)
            {
                if (item.transform == null || item.parent == null)
                    continue;

                item.transform.SetParent(item.parent, true);
                var maxIndex = item.parent.childCount - 1;
                item.transform.SetSiblingIndex(Mathf.Clamp(item.siblingIndex, 0, maxIndex));
            }
        }
    }

    static Avatar BuildRuntimeHumanoidAvatar(GameObject modelRoot, Transform hips)
    {
        if (modelRoot == null || hips == null)
        {
            Debug.LogWarning("[CharLoader] Runtime Avatar skipped: model root or Hips is missing");
            return null;
        }

        var byName = hips.GetComponentsInChildren<Transform>(true)
            .GroupBy(t => t.name)
            .ToDictionary(g => g.Key, g => g.First(), System.StringComparer.OrdinalIgnoreCase);

        var human = new List<HumanBone>();
        void Add(string humanName, params string[] candidates)
        {
            Transform bone = null;
            foreach (var candidate in candidates)
                if (byName.TryGetValue(candidate, out bone)) break;
            if (bone == null) return;
            if (System.Enum.TryParse(humanName, out HumanBodyBones humanBone) &&
                (int)humanBone >= 0 && (int)humanBone < HumanTrait.BoneName.Length)
                humanName = HumanTrait.BoneName[(int)humanBone];
            human.Add(new HumanBone
            {
                humanName = humanName,
                boneName = bone.name,
                limit = new HumanLimit { useDefaultValues = true }
            });
        }

        Add("Hips", "Hips");
        Add("Spine", "Spine");
        Add("Chest", "Spine1");
        Add("UpperChest", "Spine2");
        Add("Neck", "Neck");
        Add("Head", "Head", "Head_2");
        Add("LeftShoulder", "LeftShoulder", "LeftClavicle");
        Add("LeftUpperArm", "LeftArm");
        Add("LeftLowerArm", "LeftForeArm");
        Add("LeftHand", "LeftHand");
        Add("RightShoulder", "RightShoulder", "RightClavicle");
        Add("RightUpperArm", "RightArm");
        Add("RightLowerArm", "RightForeArm");
        Add("RightHand", "RightHand");
        Add("LeftUpperLeg", "LeftUpLeg");
        Add("LeftLowerLeg", "LeftLeg");
        Add("LeftFoot", "LeftFoot");
        Add("LeftToes", "LeftToe");
        Add("RightUpperLeg", "RightUpLeg");
        Add("RightLowerLeg", "RightLeg");
        Add("RightFoot", "RightFoot");
        Add("RightToes", "RightToe");

        Add("LeftThumbProximal", "LeftHandThumb1");
        Add("LeftThumbIntermediate", "LeftHandThumb2");
        Add("LeftThumbDistal", "LeftHandThumb3");
        Add("LeftIndexProximal", "LeftHandIndex1");
        Add("LeftIndexIntermediate", "LeftHandIndex2");
        Add("LeftIndexDistal", "LeftHandIndex3");
        Add("LeftMiddleProximal", "LeftHandMiddle1");
        Add("LeftMiddleIntermediate", "LeftHandMiddle2");
        Add("LeftMiddleDistal", "LeftHandMiddle3");
        Add("LeftRingProximal", "LeftHandRing1");
        Add("LeftRingIntermediate", "LeftHandRing2");
        Add("LeftRingDistal", "LeftHandRing3");
        Add("LeftLittleProximal", "LeftHandPinky1");
        Add("LeftLittleIntermediate", "LeftHandPinky2");
        Add("LeftLittleDistal", "LeftHandPinky3");
        Add("RightThumbProximal", "RightHandThumb1");
        Add("RightThumbIntermediate", "RightHandThumb2");
        Add("RightThumbDistal", "RightHandThumb3");
        Add("RightIndexProximal", "RightHandIndex1");
        Add("RightIndexIntermediate", "RightHandIndex2");
        Add("RightIndexDistal", "RightHandIndex3");
        Add("RightMiddleProximal", "RightHandMiddle1");
        Add("RightMiddleIntermediate", "RightHandMiddle2");
        Add("RightMiddleDistal", "RightHandMiddle3");
        Add("RightRingProximal", "RightHandRing1");
        Add("RightRingIntermediate", "RightHandRing2");
        Add("RightRingDistal", "RightHandRing3");
        Add("RightLittleProximal", "RightHandPinky1");
        Add("RightLittleIntermediate", "RightHandPinky2");
        Add("RightLittleDistal", "RightHandPinky3");

        var skeletonTransforms = new List<Transform>();
        var ancestor = hips;
        while (ancestor != null)
        {
            skeletonTransforms.Add(ancestor);
            if (ancestor == modelRoot.transform) break;
            ancestor = ancestor.parent;
        }
        skeletonTransforms.AddRange(hips.GetComponentsInChildren<Transform>(true));
        var skeleton = skeletonTransforms.Distinct().Select(t => new SkeletonBone
        {
            name = t.name,
            position = t.localPosition,
            rotation = t.localRotation,
            scale = t.localScale
        }).ToArray();

        var description = new HumanDescription
        {
            human = human.ToArray(),
            skeleton = skeleton,
            upperArmTwist = 0.5f,
            lowerArmTwist = 0.5f,
            upperLegTwist = 0.5f,
            lowerLegTwist = 0.5f,
            armStretch = 0.05f,
            legStretch = 0.05f,
            feetSpacing = 0f,
            hasTranslationDoF = false
        };

        var avatar = AvatarBuilder.BuildHumanAvatar(modelRoot, description);
        if (avatar != null) avatar.name = modelRoot.name + "_RuntimeAvatar";
        Debug.Log($"[CharLoader] Runtime Avatar: humanBones={human.Count}, skeletonBones={skeleton.Length}, " +
                  $"valid={(avatar != null && avatar.isValid)}, human={(avatar != null && avatar.isHuman)}");
        if (avatar == null || !avatar.isValid || !avatar.isHuman)
        {
            if (avatar != null) Object.Destroy(avatar);
            return null;
        }
        return avatar;
    }

    void TrySampleTPose(GameObject root, AssetBundle bundle)
    {
        if (!EnableTPoseSampling)
            return;

        var animator = root.GetComponentInChildren<Animator>(true);
        if (animator == null) return;

        var clips = bundle.LoadAllAssets<AnimationClip>();
        AnimationClip bestClip = null;
        foreach (var clip in clips)
        {
            var n = clip.name.ToLower();
            if (n.Contains("tpose") || n.Contains("t-pose"))
            {
                bestClip = clip;
                break;
            }
            if (n.Contains("idle") || n.Contains("default") || n.Contains("rest") || n.Contains("stand"))
            {
                if (bestClip == null) bestClip = clip;
            }
        }

        if (bestClip != null)
        {
            animator.enabled = true;
            animator.Play(bestClip.name, 0, 0f);
            animator.Update(0f);
            if (EnablePartBindingLogs)
                Debug.Log($"[CharLoader] T-pose from clip '{bestClip.name}'");
            return;
        }

        if (animator.avatar != null && animator.avatar.isHuman)
        {
            try
            {
                var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
                if (hips != null)
                {
                    var handler = new HumanPoseHandler(animator.avatar, hips);
                    var pose = new HumanPose();
                    handler.GetHumanPose(ref pose);
                    for (int i = 0; i < pose.muscles.Length; i++)
                        pose.muscles[i] = 0f;
                    handler.SetHumanPose(ref pose);
                    if (EnablePartBindingLogs)
                        Debug.Log($"[CharLoader] Humanoid T-pose ({pose.muscles.Length} muscles)");
                }
            }
            catch (System.Exception e)
            {
                Debug.LogWarning($"[CharLoader] HumanPoseHandler failed: {e.Message}");
            }
        }
    }

    static string[] SnapshotSkinBoneNames(SkinnedMeshRenderer renderer)
    {
        // Unity returns a fresh managed array for every .bones getter. Reading
        // it in the loop condition and index expressions made this quadratic
        // in copied references, even though the result is a linear snapshot.
        var bones = renderer.bones;
        var names = new string[bones.Length];
        for(var i=0;i<bones.Length;i++)names[i]=bones[i]!=null ? bones[i].name : null;
        return names;
    }

        // Store bone names before replacing the body, because destroyed Unity transforms become fake-null.
    void SnapshotPartBones(GameObject partRoot)
    {
        if (partRoot == null) return;
        var smrs = partRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (var smr in smrs)
        {
            if (smr.sharedMesh == null) continue;
            var names = SnapshotSkinBoneNames(smr);
            var rootName = smr.rootBone != null ? smr.rootBone.name : null;
            _partBoneSnapshots[smr] = (names, rootName);
        }
    }

        // Local facial bones only exist in head prefabs. Reparent local bones whose direct parent exists in the body skeleton.
    void FixLocalBoneHierarchy(SkinnedMeshRenderer[] smrs,ISet<Transform> preservedLocalBones=null)
    {
        var bodyBoneSet = new HashSet<Transform>(_boneMap.Values);

        // 闂佽　鍋撻柛顐ｆ礃閼茬娀鏌熺喊妯轰壕闂?SMR 閻庢鍠楀ú婊堝极閵堝棛鈻旀い鎾寸箘閻熸繈鎮橀悙闈涗粧缂?body 婵°倗濮伴崝鎴︻敁濞戙垺鍎?Transform
        var localBones = new HashSet<Transform>();
        foreach (var smr in smrs)
        {
            if (smr.sharedMesh == null) continue;
            if (ShouldPreserveLocalFaceRenderer(smr)) continue;
            foreach (var b in smr.bones)
            {
                if (b == null) continue;
                if(preservedLocalBones!=null && preservedLocalBones.Contains(b)) continue;
                if (bodyBoneSet.Contains(b)) continue;       // 閻庣懓鎲￠悡锟犲闯閸濄儳纾奸柟瀛樼箓閻?body
                                if (_boneMap.ContainsKey(b.name)) continue;
                if (IsFaceLocalBoneName(b.name)) continue;
                localBones.Add(b);
            }
        }

        int reparented = 0;
        foreach (var bone in localBones)
        {
            var parent = bone.parent;
            if (parent == null) continue;
            if (IsFaceLocalBoneName(bone.name) || IsFaceLocalBoneName(parent.name)) continue;

            // 婵炲濮撮幊搴ｇ礊鐎ｎ喗鍎庨悗娑櫭径宥夋煟閺嶃劌鍔跺┑鈽嗗弮閹瑩宕烽鐔烘殸闂佸憡鑹剧粔鎯扳叿闂?body 婵°倗濮伴崝鎴︻敁濞戞碍鍋橀柕濞垮€涢崢顒勬煛閸愵厼鐓愬褏濞€閺屽苯顓奸崱妤冩Ц
            if (!_boneMap.TryGetValue(parent.name, out var bodyParent)) continue;
            if (bone.parent == bodyParent) continue;

            var localPos = bone.localPosition;
            var localRot = bone.localRotation;
            var localScale = bone.localScale;

            bone.SetParent(bodyParent, false);
            bone.localPosition = localPos;
            bone.localRotation = localRot;
            bone.localScale = localScale;

            reparented++;
        }

        if (reparented > 0 && EnablePartBindingLogs)
            Debug.Log($"[CharLoader] Reparented {reparented} local facial bones to body skeleton");
    }

    // 闂佹椿娼块崝宀€绱炵€ｎ喖绀堢€广儱顦介埀顒€娲﹂〃銉╂嚃閳哄倻鏆犳繛鎴炴尰閻楁粓寮查锕€鐭楁俊顖濐嚙鎼村﹪姊洪幓鎺斝ら柣?mesh bindposes闂?    // bindpose[i] = bones[i].worldToLocalMatrix * smr.transform.localToWorldMatrix
        // bindpose[i] = bones[i].worldToLocalMatrix * smr.transform.localToWorldMatrix
    static void RecalcBindposes(SkinnedMeshRenderer smr)
    {
        if (smr.sharedMesh == null) return;
        var bones = smr.bones;
        if (bones == null || bones.Length == 0) return;

        // Never mutate the shared mesh asset from the bundle. Instance it once.
        var shared = smr.sharedMesh;
        Mesh mesh;
        if (shared.name != null && shared.name.EndsWith("(Clone)", System.StringComparison.Ordinal))
        {
            mesh = shared;
        }
        else
        {
            mesh = UnityEngine.Object.Instantiate(shared);
            mesh.name = shared.name + " (Clone)";
            smr.sharedMesh = mesh;
        }

        var bindposes = new Matrix4x4[bones.Length];
        var smrWorld = smr.transform.localToWorldMatrix;
        for (int i = 0; i < bones.Length; i++)
        {
            bindposes[i] = bones[i] != null
                ? bones[i].worldToLocalMatrix * smrWorld
                : Matrix4x4.identity;
        }
        mesh.bindposes = bindposes;
    }

    static void CollectTransforms(Transform t, Dictionary<string, Transform> map)
    {
        if (!map.ContainsKey(t.name))
            map[t.name] = t;
        foreach (Transform child in t)
            CollectTransforms(child, map);
    }

    // 闂佸啿鍘滈崑鎾绘煃閸忓浜鹃梺鍐插帨閸?Material migration (unchanged) 闂佸啿鍘滈崑鎾绘煃閸忓浜鹃梺鍐插帨閸?

    private void FixMaterials(GameObject root)
    {
        EnsureFallbackMaterial();
        var renderers = root.GetComponentsInChildren<Renderer>(true);
        bool isBodyPart = root != null && root.name == "Body";
        bool isHeadPart = root != null && root.name == "Head";
        bool isHairPart = root != null && root.name == "Hair";
        bool isAccessoryPart = !isBodyPart && !isHeadPart && !isHairPart;
        // Original shader path is opt-in via OriginalGameShaders / part toggles.
        // Globals (CharacterShaderManager buffers + unshadowed self-shadow RT)
        // are bound before applying original materials.
        if (UseOriginalGameShaders)
        {
            var globalsPerf = StartPerf();
            RecoveredPrismShaderGlobals.Initialize();
            LogPerf("FixMaterials/ShaderGlobals " + root.name, globalsPerf);
        }

        bool allowOriginalForPart =
            UseOriginalGameShaders &&
            ((isHairPart && UseOriginalHairShaders) ||
             (isAccessoryPart && UseOriginalAccessoryShaders) ||
             (isBodyPart && UseOriginalBodyShaders) ||
             (isHeadPart && UseOriginalHeadShaders));
        if (isHairPart)
            RemoveHairFakeShadowSubmeshes(root);

        if (!UseOriginalGameShaders)
        {
            // Capture before the early-return PBR migration. PBR does not retain
            // native shade colors, controls, or ShadeTex; cloning it back onto
            // Anim2D3D silently substitutes shader defaults for those inputs.
            foreach (var renderer in renderers)
            {
                var originals = renderer.sharedMaterials;
                for (var slot = 0; slot < originals.Length; slot++)
                    GetOrRememberOriginalCharacterMaterial(GetCharacterMaterialCacheKey(root, renderer, slot), originals[slot]);
            }
            FixMaterialsFastPreview(root, renderers, isHeadPart, isHairPart);
            return;
        }

        var whiteDiagnostics = new List<WhiteMaterialDiagnostic>();
        int keptOriginalGameShaders = 0;
        int remappedOriginalGameShaders = 0;
        int remapped = 0;
        int skippedBodyOriginalShaders = 0;
        int skippedHeadOriginalShaders = 0;
        int inferredOriginalShaderNames = 0;
        var originalShaderUseCounts = new Dictionary<string, int>();
        var fallbackShaderUseCounts = new Dictionary<string, int>();
        var inferredShaderCounts = new Dictionary<string, int>();
        HashSet<Renderer> gameColorRenderers = null;
        PrismCharacterSkinColors.SkinColors masterColors = default;
        var appliedMasterColors = 0;
        if ((isBodyPart || isHairPart || isHeadPart) && UseOriginalGameShaders && int.TryParse(_currentCharacterId, out var colorCharacterId) &&
            PrismCharacterSkinColors.TryGet(colorCharacterId, out masterColors))
        {
            gameColorRenderers = new HashSet<Renderer>();
            IEnumerable<PRISM.IPartsMeta> metadata = isBodyPart
                ? root.GetComponentsInChildren<PRISM.DressMetaComponent>(true)
                : isHairPart
                    ? root.GetComponentsInChildren<PRISM.HairMetaComponent>(true)
                    : root.GetComponentsInChildren<PRISM.FaceMetaComponent>(true);
            foreach (var meta in metadata)
                if (meta.MeshRenderers != null)
                    foreach (var renderer in meta.MeshRenderers)
                        if (renderer != null && renderer.transform.IsChildOf(root.transform)) gameColorRenderers.Add(renderer);
        }
        foreach (var r in renderers)
        {
            var rendererPerf = StartPerf();
            var materialsReadPerf = StartPerf();
            var mats = r.sharedMaterials;
            LogPerf("FixMaterials/ReadMaterials " + root.name + "/" + r.name, materialsReadPerf);
            if (mats == null || mats.Length == 0) continue;

            var newMats = new Material[mats.Length];
            bool changed = false;

            for (int i = 0; i < mats.Length; i++)
            {
                var lookupPerf = StartPerf();
                var src = mats[i];
                if (src == null || src.shader == null) { newMats[i] = src; continue; }

                var cacheKey = GetCharacterMaterialCacheKey(root, r, i);
                var originalSrc = GetOrRememberOriginalCharacterMaterial(cacheKey, src);
                // Original toggle must NOT LoadCatalogMaterial/LoadWithDeps — that freezes the player
                // after character ABs are already resident. Runtime mats already have MatRestore textures.
                Material materialSource;
                if (UseOriginalGameShaders)
                    materialSource = originalSrc ?? src;
                else
                    materialSource = LoadCatalogMaterial(originalSrc != null ? originalSrc.name : src.name) ?? originalSrc ?? src;
                var shaderName = src.shader.name ?? "";
                var originalShaderName = materialSource != null && materialSource.shader != null ? materialSource.shader.name ?? "" : shaderName;
                if (!IsRecoveredOriginalShaderCandidate(originalShaderName))
                {
                    // Dep-map lookup only (no AB load).
                    var dependencyShaderName = InferRecoveredOriginalShaderNameFromMaterialDependencies(materialSource != null ? materialSource.name : src.name);
                    if (!string.IsNullOrEmpty(dependencyShaderName))
                    {
                        originalShaderName = dependencyShaderName;
                        inferredOriginalShaderNames++;
                        BumpCount(inferredShaderCounts, originalShaderName);
                    }
                }
                if (!IsRecoveredOriginalShaderCandidate(originalShaderName))
                {
                    originalShaderName = InferRecoveredOriginalShaderName(shaderName, materialSource != null ? materialSource.name : src.name, isHeadPart, isHairPart);
                    if (IsRecoveredOriginalShaderCandidate(originalShaderName))
                    {
                        inferredOriginalShaderNames++;
                        BumpCount(inferredShaderCounts, originalShaderName);
                    }
                }

                var isGameShader = IsPrismGameShader(shaderName) || IsPrismGameShader(originalShaderName);
                var allowOriginalForMaterial = allowOriginalForPart ||
                    (UseOriginalGameShaders && isBodyPart && UseOriginalBodyShaders && IsBodyOriginalShaderCategoryEnabled(materialSource.name, originalShaderName)) ||
                    (UseOriginalGameShaders && isHeadPart && UseOriginalHeadShaders && IsHeadOriginalShaderCategoryEnabled(materialSource.name, originalShaderName));

                if (isBodyPart && UseOriginalGameShaders && !allowOriginalForMaterial && isGameShader && IsRecoveredOriginalShaderCandidate(originalShaderName))
                    skippedBodyOriginalShaders++;
                if (isHeadPart && UseOriginalGameShaders && !allowOriginalForMaterial && isGameShader && IsRecoveredOriginalShaderCandidate(originalShaderName))
                    skippedHeadOriginalShaders++;
                LogPerf("FixMaterials/SlotLookup " + root.name + "/" + r.name + "/" + src.name, lookupPerf);

                if (allowOriginalForMaterial && isGameShader && IsRecoveredOriginalShaderCandidate(originalShaderName))
                {
                    var originalMaterialPerf = StartPerf();
                    // Recovered Anim2D3D/EyeBall ships stripped player bytecode and paints white
                    // sclera/iris incorrectly in this viewer. Always bridge eyes to Prism/EyeBall.
                    if (IsEyeBallMaterialKey((materialSource != null ? materialSource.name : src.name) ?? "") ||
                        ContainsIgnoreCase(originalShaderName, "EyeBall") ||
                        ContainsIgnoreCase(shaderName, "EyeBall"))
                    {
                        var eyeBridge = FindGameShaderFallback("Anim2D3D/EyeBall", isHeadPart, isHairPart);
                        if (eyeBridge != null)
                        {
                            var eyeMat = MigrateMaterial(materialSource, eyeBridge);
                            if (isHeadPart)
                                ApplyEquippedEyeInputs(eyeMat, materialSource);
                            ApplyEyeBallRestParameters(eyeMat, materialSource != null ? materialSource.name : src.name, null);
                            newMats[i] = eyeMat;
                            remapped++;
                            BumpCount(fallbackShaderUseCounts, eyeBridge.name);
                            changed = true;
                            continue;
                        }
                    }

                    if (RecoveredPrismOriginalShaders.TryGetCompatibleShader(originalShaderName, isHeadPart, isHairPart, out var originalShader, out var originalReason))
                    {
                        try
                        {
                            var sourceShaderForCount = materialSource.shader;
                            Material originalMaterial = CloneMaterialForMode(materialSource, originalShader);
                            if (System.Environment.GetCommandLineArgs().Contains("-prismFacePartsProbe") &&
                                ContainsIgnoreCase(originalShaderName, "NormalTextureMaskBlend"))
                                Debug.Log("[FacePartsProbe] source material=" + materialSource.name +
                                    " color=" + (materialSource.HasProperty("_Color") ? materialSource.GetColor("_Color").ToString("F4") : "missing") +
                                    " blend=" + (materialSource.HasProperty("_BlendSrcFactor") ? materialSource.GetFloat("_BlendSrcFactor").ToString() : "missing") + "/" +
                                    (materialSource.HasProperty("_BlendDstFactor") ? materialSource.GetFloat("_BlendDstFactor").ToString() : "missing") +
                                    " cloneColor=" + (originalMaterial.HasProperty("_Color") ? originalMaterial.GetColor("_Color").ToString("F4") : "missing") +
                                    " cloneBlend=" + (originalMaterial.HasProperty("_BlendSrcFactor") ? originalMaterial.GetFloat("_BlendSrcFactor").ToString() : "missing") + "/" +
                                    (originalMaterial.HasProperty("_BlendDstFactor") ? originalMaterial.GetFloat("_BlendDstFactor").ToString() : "missing"));
                            if (sourceShaderForCount != originalShader)
                                remappedOriginalGameShaders++;

                            // Skip catalog texture re-fetch on toggle (LoadWithDeps freezes). MatRestore already filled slots.
                            // Only fill missing placeholders via PrepareMaterial.
                            if (!HasUsableTexture(originalMaterial, "_MainTex") &&
                                !HasUsableTexture(originalMaterial, "_BaseTex") &&
                                !HasUsableTexture(originalMaterial, "_BaseMap"))
                            {
                                var texturePerf = StartPerf();
                                TryApplyPrecompiledMaterialTextures(materialSource, originalMaterial);
                                LogPerf("FixMaterials/IndexedTextures " + materialSource.name, texturePerf);
                                texturePerf = StartPerf();
                                TryApplyExactCatalogEffectTextures(materialSource, originalMaterial);
                                LogPerf("FixMaterials/EffectTextures " + materialSource.name, texturePerf);
                            }
                            var preparePerf = StartPerf();
                            RecoveredPrismOriginalShaders.PrepareMaterial(originalMaterial);
                            LogPerf("FixMaterials/PrepareMaterial " + materialSource.name, preparePerf);
                            RecoveredPrismShaderGlobals.SetCharacterIndex(originalMaterial, 0);
                            var fallbackShaderForOriginal = FindGameShaderFallback(originalShaderName, isHeadPart, isHairPart);
                            if (ShouldFallbackOriginalMaterial(originalMaterial, materialSource, isHeadPart, isBodyPart, isHairPart) &&
                                fallbackShaderForOriginal != null)
                            {
                                var fallbackMaterial = MigrateMaterial(materialSource, fallbackShaderForOriginal);
                                newMats[i] = fallbackMaterial;
                                remapped++;
                                BumpCount(fallbackShaderUseCounts, fallbackShaderForOriginal.name);
                                changed = true;
                                LogPerf("FixMaterials/OriginalSlot " + root.name + "/" + r.name + "/" + materialSource.name, originalMaterialPerf);
                                continue;
                            }

                            if (i == 0 && gameColorRenderers != null && gameColorRenderers.Contains(r) &&
                                (isBodyPart ? PrismCharacterSkinColors.ApplyDressPrimary(originalMaterial, materialSource.name, masterColors) :
                                    isHairPart ? PrismCharacterSkinColors.ApplyHair(originalMaterial, masterColors) :
                                    PrismCharacterSkinColors.ApplyFaceMeta(originalMaterial, masterColors)))
                                appliedMasterColors++;
                            newMats[i] = originalMaterial;
                            keptOriginalGameShaders++;
                            BumpCount(originalShaderUseCounts, originalShader.name);
                            changed = true;
                            if (remappedOriginalGameShaders <= 12 && originalReason.IndexOf("mapped", System.StringComparison.OrdinalIgnoreCase) >= 0)
                                Debug.Log($"[CharLoader] Original shader compatible map: '{src.name}' {originalShaderName} -> {originalShader.name} ({originalReason})");
                            LogPerf("FixMaterials/OriginalSlot " + root.name + "/" + r.name + "/" + materialSource.name, originalMaterialPerf);
                            continue;
                        }
                        catch (System.Exception ex)
                        {
                            Debug.LogWarning($"[CharLoader] Original shader recovery failed for '{src.name}' ({originalShaderName} -> {originalShader.name}): {ex.Message}");
                        }
                    }
                    else
                    {
                        Debug.LogWarning($"[CharLoader] Original shader unavailable for '{src.name}' ({originalShaderName}): {originalReason}");
                    }
                }

                // Default to the visible reconstructed preview shaders.  The
                // original player shaders are still available behind the UI toggle
                // while their remaining PRISM renderer state is being recovered.
                Shader newShader = null;
                if (isBodyPart && IsBodyDressMaterial(materialSource.name))
                    newShader = FindFirstSupportedShader("Prism/Toon", "Universal Render Pipeline/Lit", "Standard");
                else if (isGameShader)
                    newShader = FindGameShaderFallback(originalShaderName, isHeadPart, isHairPart);

                if (newShader == null || newShader == src.shader)
                {
                    newMats[i] = src;
                    continue;
                }

                try
                {
                    newMats[i] = MigrateMaterial(materialSource, newShader);
                    CollectWhiteMaterialDiagnostic(root.name, r, materialSource, newMats[i], whiteDiagnostics);
                    remapped++;
                    BumpCount(fallbackShaderUseCounts, newShader.name);
                    changed = true;
                }
                catch (System.Exception ex)
                {
                    Debug.LogWarning($"[CharLoader] Material migration failed for '{src.name}' ({src.shader.name} -> {newShader.name}): {ex.Message}");
                    newMats[i] = src;
                }
            }

            var assignPerf = StartPerf();
            if (changed)
                r.sharedMaterials = newMats;
            LogPerf("FixMaterials/AssignMaterials " + root.name + "/" + r.name, assignPerf);
            LogPerf("FixMaterials/Renderer " + root.name + "/" + r.name + " slots=" + mats.Length, rendererPerf);
        }
        // Always log one line when original path is active so player/editor can verify keep vs Prism bridge.
        if (UseOriginalGameShaders || EnableMaterialSummaryLogs)
            Debug.Log($"[CharLoader] Material mode={(UseOriginalGameShaders ? "OriginalExperimental" : "VisiblePreview")}, original kept={keptOriginalGameShaders}, original remaps={remappedOriginalGameShaders}, fallback remaps={remapped}, body original skipped={skippedBodyOriginalShaders}, head original skipped={skippedHeadOriginalShaders}, inferred original={inferredOriginalShaderNames} on '{root.name}'");
        if (UseOriginalGameShaders)
            Debug.Log($"[CharLoader][ShaderSummary] root='{root.name}' original=[{FormatCounts(originalShaderUseCounts)}] fallback=[{FormatCounts(fallbackShaderUseCounts)}] inferred=[{FormatCounts(inferredShaderCounts)}]");
        if (appliedMasterColors > 0)
            Debug.Log($"[CharLoader] Master {(isBodyPart ? "body" : isHairPart ? "hair" : "face")} lighting char={_currentCharacterId} {(isBodyPart ? "DressMeta" : isHairPart ? "HairMeta" : "FaceMeta")} primary slots={appliedMasterColors}");
        if (EnableWhiteMaterialDiagnostics)
            LogWhiteMaterialDiagnostics(root.name, whiteDiagnostics);
    }

    private void FixMaterialsFastPreview(GameObject root, Renderer[] renderers, bool isHeadPart, bool isHairPart)
    {
        if (renderers == null) return;

        // Original OFF: default path is PBR (URP Lit / Standard) with original
        // base map + color. Eyes stay on Prism/EyeBall so iris UV / gaze still work.
        var pbrCount = 0;
        var eyeCount = 0;
        var kept = 0;
        var skipped = 0;
        foreach (var renderer in renderers)
        {
            if (renderer == null) continue;
            // Prefer instance materials so we never write back into shared AB mats.
            var mats = Application.isPlaying ? renderer.materials : renderer.sharedMaterials;
            if (mats == null || mats.Length == 0) continue;

            var changed = false;
            for (var i = 0; i < mats.Length; i++)
            {
                var src = mats[i];
                if (src == null || src.shader == null)
                {
                    skipped++;
                    continue;
                }

                var shaderName = src.shader.name ?? "";
                if (IsDefaultPbrShader(shaderName))
                {
                    FixDefaultPbrMaterialDefaults(src, src);
                    kept++;
                    continue;
                }

                if (shaderName.IndexOf("Prism/EyeBall", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    eyeCount++;
                    continue;
                }

                // Remap every Prism / recovered / toon-like surface to default PBR.
                if (!IsPrismGameShader(shaderName) &&
                    !IsRecoveredOriginalShaderCandidate(shaderName) &&
                    shaderName.IndexOf("Prism/", System.StringComparison.OrdinalIgnoreCase) < 0)
                {
                    skipped++;
                    continue;
                }

                var fallbackShader = FindDefaultPreviewShader(shaderName, src.name, isHeadPart, isHairPart);
                if (fallbackShader == null)
                {
                    skipped++;
                    continue;
                }

                // Same-shader identity only allowed for EyeBall bridge.
                if (fallbackShader == src.shader &&
                    fallbackShader.name.IndexOf("EyeBall", System.StringComparison.OrdinalIgnoreCase) < 0)
                {
                    // Force URP Lit even if FindFirstSupportedShader somehow returned current.
                    fallbackShader = FindFirstSupportedShader(
                        "Universal Render Pipeline/Lit",
                        "Standard",
                        "Universal Render Pipeline/Simple Lit");
                    if (fallbackShader == null || fallbackShader == src.shader)
                    {
                        skipped++;
                        continue;
                    }
                }

                try
                {
                    var migrated = MigrateMaterialFastPreview(src, fallbackShader);
                    if (migrated == null)
                    {
                        skipped++;
                        continue;
                    }
                    FixDefaultPbrMaterialDefaults(src, migrated);
                    mats[i] = migrated;
                    changed = true;
                    if (IsDefaultPbrShader(migrated.shader != null ? migrated.shader.name : ""))
                        pbrCount++;
                    else if (migrated.shader != null &&
                             migrated.shader.name.IndexOf("EyeBall", System.StringComparison.OrdinalIgnoreCase) >= 0)
                        eyeCount++;
                }
                catch (System.Exception ex)
                {
                    Debug.LogWarning($"[CharLoader] Fast material migration failed for '{src.name}' ({shaderName} -> {fallbackShader.name}): {ex.Message}");
                }
            }

            if (changed)
            {
                if (Application.isPlaying)
                    renderer.materials = mats;
                else
                    renderer.sharedMaterials = mats;
            }
        }

        Debug.Log(
            $"[CharLoader] Default PBR preview on '{(root != null ? root.name : "?")}': " +
            $"pbr={pbrCount}, eyeBridge={eyeCount}, alreadyPbr={kept}, skipped={skipped}");
    }

    private static void BumpCount(Dictionary<string, int> counts, string key)
    {
        if (counts == null || string.IsNullOrEmpty(key))
            return;
        counts.TryGetValue(key, out var value);
        counts[key] = value + 1;
    }

    private static string FormatCounts(Dictionary<string, int> counts)
    {
        if (counts == null || counts.Count == 0)
            return "";
        return string.Join(", ", counts.OrderByDescending(x => x.Value).ThenBy(x => x.Key).Select(x => x.Key + "=" + x.Value));
    }

    private Material GetOrRememberOriginalCharacterMaterial(string key, Material current)
    {
        if (string.IsNullOrEmpty(key) || current == null)
            return current;

        if (_characterOriginalMaterials.TryGetValue(key, out var remembered) && remembered != null)
            return remembered;

        var shaderName = current.shader != null ? current.shader.name ?? "" : "";
        if (IsRecoveredOriginalShaderCandidate(shaderName))
            _characterOriginalMaterials[key] = current;

        return current;
    }

    private static string GetCharacterMaterialCacheKey(GameObject root, Renderer renderer, int slot)
    {
        if (root == null || renderer == null)
            return null;

        return root.GetInstanceID() + ":" + GetTransformPath(renderer.transform, root.transform) + "#" + slot;
    }

    private static Material CloneMaterialForMode(Material source, Shader expectedShader)
    {
        if (source == null)
            return null;

        var clone = new Material(source) { name = source.name };
        if (expectedShader != null && clone.shader != expectedShader)
            clone.shader = expectedShader;
        return clone;
    }

    private static bool ShouldFallbackOriginalMaterial(Material originalMaterial, Material sourceMaterial, bool isHeadPart, bool isBodyPart, bool isHairPart)
    {
        if (originalMaterial == null || originalMaterial.shader == null)
            return true;

        var materialName = sourceMaterial != null ? sourceMaterial.name ?? "" : originalMaterial.name ?? "";
        var shaderName = originalMaterial.shader.name ?? "";
        var key = (materialName + " " + shaderName).ToLowerInvariant();

        // Recovered EyeBall is supported by Unity but stripped; force Prism bridge.
        if (ContainsIgnoreCase(shaderName, "EyeBall") ||
            IsEyeBallMaterialKey(materialName.ToLowerInvariant()) ||
            key.Contains("eyesclera") ||
            key.Contains("m_eye_l") ||
            key.Contains("m_eye_r"))
            return true;

        if (originalMaterial.HasProperty("_Color") && originalMaterial.GetColor("_Color").a <= 0.02f)
            return true;

        var hasMainTex = HasUsableTexture(originalMaterial, "_MainTex") ||
                         HasUsableTexture(originalMaterial, "_BaseTex") ||
                         HasUsableTexture(originalMaterial, "_BaseMap") ||
                         HasUsableTexture(originalMaterial, "_IrisTex");

        if (hasMainTex)
            return false;

        // Outline/bloom body-skin often uses catalog textures not yet bound as _MainTex
        // at clone time; still allow original if any common map slot is filled.
        var hasAnyMap = HasUsableTexture(originalMaterial, "_ShadeTex") ||
                        HasUsableTexture(originalMaterial, "_OutlineTex") ||
                        HasUsableTexture(originalMaterial, "_BumpMap") ||
                        HasUsableTexture(originalMaterial, "_NormalTex") ||
                        HasUsableTexture(originalMaterial, "_MaskTex") ||
                        HasUsableTexture(originalMaterial, "_BlendTex");
        if (hasAnyMap &&
            (ContainsIgnoreCase(shaderName, "CharacterOutline") ||
             ContainsIgnoreCase(shaderName, "CharacterUnlit") ||
             ContainsIgnoreCase(shaderName, "NormalTexture") ||
             ContainsIgnoreCase(shaderName, "Hair")))
            return false;

        var explicitMask = key.Contains("hole") ||
                           key.Contains("masktexture") ||
                           key.Contains("maskedrigid") ||
                           key.Contains("mouth_inner");
        if (explicitMask)
            return false;

        // Head without maps still falls back (avoids black face holes).
        if (isHeadPart)
            return true;

        // Body skin without any usable map → Prism Toon guard; dress without map keeps original
        // (PrepareMaterial fills white placeholders).
        if (isBodyPart && (key.Contains("_skin_") || key.Contains("bodyskin") || key.Contains("hand") || key.Contains("leg")))
            return true;

        return false;
    }

    private static bool HasUsableTexture(Material material, string property)
    {
        return material != null &&
               material.HasProperty(property) &&
               material.GetTexture(property) != null &&
               !IsPlaceholderTexture(material.GetTexture(property));
    }

    private static Shader FindGameShaderFallback(string shaderName, bool isHeadPart, bool isHairPart)
    {
        // Legacy name: used by original-toggle fallbacks and default preview.
        return FindDefaultPreviewShader(shaderName, null, isHeadPart, isHairPart);
    }

    /// <summary>
    /// Default (Original OFF) materials: PBR with original base color/map.
    /// EyeBall stays Prism so iris UV / gaze channel still works.
    /// </summary>
    private static Shader FindDefaultPreviewShader(
        string shaderName, string materialName, bool isHeadPart, bool isHairPart)
    {
        if (ContainsIgnoreCase(shaderName, "EyeBall") ||
            ContainsIgnoreCase(shaderName, "Iris") ||
            IsEyeBallMaterialKey((materialName ?? "").ToLowerInvariant()))
            return FindFirstSupportedShader(
                "Prism/EyeBall",
                "Universal Render Pipeline/Lit",
                "Standard",
                "Prism/Face",
                "Prism/Toon");

        // User request: when original is off, use default PBR tinted with original colors.
        return FindFirstSupportedShader(
            "Universal Render Pipeline/Lit",
            "Standard",
            "Universal Render Pipeline/Simple Lit",
            "Prism/Toon",
            "Unlit/Texture");
    }

    private static bool IsDefaultPbrShader(string shaderName)
    {
        if (string.IsNullOrEmpty(shaderName))
            return false;
        return shaderName.IndexOf("Universal Render Pipeline/Lit", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
               shaderName.IndexOf("Universal Render Pipeline/Simple Lit", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
               shaderName.Equals("Standard", System.StringComparison.OrdinalIgnoreCase) ||
               shaderName.IndexOf("Standard (Specular setup)", System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static void FixDefaultPbrMaterialDefaults(Material src, Material dst)
    {
        if (dst == null || dst.shader == null || !IsDefaultPbrShader(dst.shader.name))
            return;

        // Pull base map from common game slots if URP Lit still empty.
        if ((!dst.HasProperty("_BaseMap") || dst.GetTexture("_BaseMap") == null) &&
            (!dst.HasProperty("_MainTex") || dst.GetTexture("_MainTex") == null))
        {
            Texture baseTex = null;
            if (src != null)
            {
                foreach (var prop in new[] { "_MainTex", "_BaseTex", "_BaseMap", "_Diffuse", "_Albedo", "_ColorMap" })
                {
                    if (!src.HasProperty(prop)) continue;
                    var tex = src.GetTexture(prop);
                    if (tex == null || IsPlaceholderTexture(tex)) continue;
                    baseTex = tex;
                    break;
                }
            }
            if (baseTex != null)
            {
                if (dst.HasProperty("_BaseMap")) dst.SetTexture("_BaseMap", baseTex);
                if (dst.HasProperty("_MainTex")) dst.SetTexture("_MainTex", baseTex);
            }
        }

        // Sync _BaseMap ↔ _MainTex for URP/Built-in dual binding.
        if (dst.HasProperty("_BaseMap") && dst.HasProperty("_MainTex"))
        {
            var baseMap = dst.GetTexture("_BaseMap");
            var mainTex = dst.GetTexture("_MainTex");
            if (baseMap == null && mainTex != null) dst.SetTexture("_BaseMap", mainTex);
            if (mainTex == null && baseMap != null) dst.SetTexture("_MainTex", baseMap);
        }

        // Original color: prefer game _Color / _BaseColor / bright-dark mid.
        var color = Color.white;
        var hasColor = false;
        if (src != null)
        {
            foreach (var prop in new[] { "_Color", "_BaseColor", "_MainColor", "_Tint", "_BrightColor" })
            {
                if (!src.HasProperty(prop)) continue;
                var c = src.GetColor(prop);
                if (c.a <= 0.02f) continue;
                if (c.r + c.g + c.b < 0.02f) continue;
                color = c;
                hasColor = true;
                break;
            }
            // Costume outline materials often only have Dark/Bright.
            if (!hasColor && src.HasProperty("_DarkColor") && src.HasProperty("_BrightColor"))
            {
                var d = src.GetColor("_DarkColor");
                var b = src.GetColor("_BrightColor");
                color = Color.Lerp(d, b, 0.55f);
                color.a = 1f;
                hasColor = true;
            }
        }

        var hasMap = (dst.HasProperty("_BaseMap") && dst.GetTexture("_BaseMap") != null) ||
                     (dst.HasProperty("_MainTex") && dst.GetTexture("_MainTex") != null);
        // With a real albedo map, keep tint near white so texture is not double-darkened.
        if (hasMap)
            color = Color.white;
        else if (!hasColor)
            color = new Color(0.72f, 0.72f, 0.72f, 1f);

        if (dst.HasProperty("_BaseColor"))
            dst.SetColor("_BaseColor", color);
        if (dst.HasProperty("_Color"))
            dst.SetColor("_Color", color);

        // Soft non-metal character look.
        if (dst.HasProperty("_Metallic"))
            dst.SetFloat("_Metallic", 0f);
        if (dst.HasProperty("_Glossiness"))
            dst.SetFloat("_Glossiness", 0.35f);
        if (dst.HasProperty("_Smoothness"))
            dst.SetFloat("_Smoothness", 0.35f);
        if (dst.HasProperty("_WorkflowMode"))
            dst.SetFloat("_WorkflowMode", 1f); // Metallic
        if (dst.HasProperty("_Surface"))
            dst.SetFloat("_Surface", 0f);
        if (dst.HasProperty("_Cull"))
            dst.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
        if (dst.HasProperty("_ZWrite"))
            dst.SetFloat("_ZWrite", 1f);

        // URP Lit keywords
        if (dst.HasProperty("_BaseMap") && dst.GetTexture("_BaseMap") != null)
            dst.EnableKeyword("_BASEMAP");
        dst.DisableKeyword("_ALPHATEST_ON");
        dst.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
        dst.renderQueue = 2000;
    }

    private static bool IsPrismGameShader(string shaderName)
    {
        return ContainsIgnoreCase(shaderName, "Anim2D3D") ||
               ContainsIgnoreCase(shaderName, "Character") ||
               ContainsIgnoreCase(shaderName, "Toon") ||
               ContainsIgnoreCase(shaderName, "Face") ||
               ContainsIgnoreCase(shaderName, "Eye") ||
               ContainsIgnoreCase(shaderName, "Hair") ||
               ContainsIgnoreCase(shaderName, "Mask") ||
               ContainsIgnoreCase(shaderName, "Hidden");
    }

    private static bool IsRecoveredOriginalShaderCandidate(string shaderName)
    {
        return ContainsIgnoreCase(shaderName, "Anim2D3D");
    }

    private bool IsBodyOriginalShaderCategoryEnabled(string materialName, string originalShaderName)
    {
        // Dress / non-skin body always allowed when body original is on.
        if (!IsBodySkinMaterial(materialName))
            return true;

        // Skin: prefer CharacterOutline (game body skin). Soft-allow other recovered
        // Anim2D3D candidates so whole-model original path is not over-gated; texture
        // safety still runs in ShouldFallbackOriginalMaterial.
        if (IsRecoveredOriginalShaderCandidate(originalShaderName))
            return true;

        // Last resort: only keep outline skin when native skin color texture exists.
        return ContainsIgnoreCase(originalShaderName, "CharacterOutline") &&
               MaterialDependenciesContainSkinColorTexture(materialName);
    }

    private static bool IsBodySkinMaterial(string materialName)
    {
        var key = (materialName ?? "").ToLowerInvariant();
        return key.Contains("_skin") || key.Contains("skin_") || key.EndsWith("skin") ||
               key.Contains("body_skin") || key.Contains("hand") || key.Contains("leg");
    }

    private static bool IsBodyDressMaterial(string materialName)
    {
        var key = (materialName ?? "").ToLowerInvariant();
        return key.Contains("_dress") || key.Contains("dress_") ||
               key.Contains("cloth") || key.Contains("skirt") ||
               key.Contains("ribbon") || key.Contains("sleeve") ||
               key.Contains("shoe") || key.Contains("boots") ||
               key.Contains("sock") || key.Contains("glove");
    }

    private static string InferRecoveredOriginalShaderName(string shaderName, string materialName, bool isHeadPart, bool isHairPart)
    {
        if (IsRecoveredOriginalShaderCandidate(shaderName))
            return shaderName;

        if (isHairPart || ContainsIgnoreCase(shaderName, "Hair") || ContainsIgnoreCase(materialName, "hair"))
            return "Anim2D3D/Hair";

        if (isHeadPart)
        {
            if (ContainsIgnoreCase(materialName, "eye_l") || ContainsIgnoreCase(materialName, "eye_r") ||
                ContainsIgnoreCase(materialName, "eyesclera") || ContainsIgnoreCase(materialName, "iris") ||
                ContainsIgnoreCase(materialName, "eyeball"))
                return "Anim2D3D/EyeBall";
            if (ContainsIgnoreCase(materialName, "eyebrow") || ContainsIgnoreCase(materialName, "eyelash"))
                return "Anim2D3D/Character Unlit";
            if (ContainsIgnoreCase(materialName, "mouth_inner"))
                return "Anim2D3D/MaskedRigid";
            if (ContainsIgnoreCase(materialName, "faceop") || ContainsIgnoreCase(materialName, "cheek"))
                return "Anim2D3D/NormalTextureMaskBlend";
            if (ContainsIgnoreCase(materialName, "hole") || ContainsIgnoreCase(materialName, "mask"))
                return "Anim2D3D/MaskTexture";
            if (ContainsIgnoreCase(materialName, "face") || ContainsIgnoreCase(materialName, "mouth") || ContainsIgnoreCase(materialName, "teeth"))
                return "Anim2D3D/CharacterOutline";
        }

        return shaderName;
    }

    private static bool IsHeadOriginalShaderCategoryEnabled(string materialName, string originalShaderName)
    {
        if (ContainsIgnoreCase(materialName, "eye_l") ||
            ContainsIgnoreCase(materialName, "eye_r") ||
            ContainsIgnoreCase(materialName, "eyesclera") ||
            ContainsIgnoreCase(materialName, "iris") ||
            ContainsIgnoreCase(originalShaderName, "EyeBall"))
            return UseOriginalHeadEyeShaders;

        if (ContainsIgnoreCase(materialName, "eyebrow") ||
            ContainsIgnoreCase(materialName, "eyelash") ||
            ContainsIgnoreCase(originalShaderName, "Character Unlit"))
            return UseOriginalHeadBrowShaders;

        if (ContainsIgnoreCase(materialName, "hole") ||
            ContainsIgnoreCase(materialName, "mask") ||
            ContainsIgnoreCase(materialName, "mouth_inner") ||
            ContainsIgnoreCase(originalShaderName, "MaskTexture") ||
            ContainsIgnoreCase(originalShaderName, "MaskedRigid"))
            return UseOriginalHeadMaskShaders;

        if (ContainsIgnoreCase(materialName, "face") ||
            ContainsIgnoreCase(materialName, "mouth") ||
            ContainsIgnoreCase(materialName, "teeth") ||
            ContainsIgnoreCase(materialName, "cheek") ||
            ContainsIgnoreCase(originalShaderName, "CharacterOutline") ||
            ContainsIgnoreCase(originalShaderName, "NormalTextureMaskBlend"))
            return UseOriginalHeadFaceShaders;

        return false;
    }

    private static bool ContainsIgnoreCase(string value, string token)
    {
        return !string.IsNullOrEmpty(value) &&
               value.IndexOf(token, System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// Anim2D3D/FakeShadow is a game-only projected hair-shadow pass.  Rendering it
    /// with a normal fallback shader turns the whole auxiliary submesh opaque white.
    /// Keep the real hair submeshes and remove only the FakeShadow index ranges.
    /// </summary>
    static void RemoveHairFakeShadowSubmeshes(GameObject hairRoot)
    {
        if (hairRoot == null) return;

        foreach (var renderer in hairRoot.GetComponentsInChildren<Renderer>(true))
        {
            var materials = renderer.sharedMaterials;
            if (materials == null || materials.Length == 0) continue;

            Mesh source = null;
            if (renderer is SkinnedMeshRenderer smr)
                source = smr.sharedMesh;
            else
                source = renderer.GetComponent<MeshFilter>()?.sharedMesh;
            if (source == null) continue;

            var shadowSlots = new List<int>();
            for (var i = 0; i < materials.Length; i++)
            {
                var material = materials[i];
                if (material == null) continue;
                var shaderName = material.shader != null ? material.shader.name : "";
                if (shaderName.IndexOf("FakeShadow", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                    material.name.IndexOf("hairshadow", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    shadowSlots.Add(i);
            }
            if (shadowSlots.Count == 0) continue;

            // Unity draws surplus materials by repeating the last submesh.
            // Preserve those projection draws outside the hair color and export slots.
            var surplusSlots = new HashSet<int>(shadowSlots.Where(i => i >= source.subMeshCount));
            if (surplusSlots.Count > 0)
            {
                if (renderer is SkinnedMeshRenderer hair && source.subMeshCount > 0)
                    foreach (var slot in shadowSlots)
                        if (surplusSlots.Contains(slot))
                            PrismHairProjections.Preserve(hairRoot, hair, source.subMeshCount - 1, materials[slot]);
                renderer.sharedMaterials = materials.Where((_, i) => !surplusSlots.Contains(i)).ToArray();
            }

            var realShadowSlots = shadowSlots.Where(i => i < source.subMeshCount).ToList();
            if (realShadowSlots.Count == 0)
            {
                if (EnablePartBindingLogs)
                    Debug.Log($"[CharLoader] Removed surplus FakeShadow hair material: renderer={renderer.name}, " +
                              $"submeshes={source.subMeshCount}, oldMaterials={materials.Length}, " +
                              $"newMaterials={renderer.sharedMaterials.Length}");
                continue;
            }

            var mesh = Object.Instantiate(source);
            mesh.name = source.name;
            var removedIndices = 0L;
            try
            {
                foreach (var slot in realShadowSlots)
                {
                    removedIndices += (long)mesh.GetIndexCount(slot);
                    mesh.SetSubMesh(slot,
                        new SubMeshDescriptor(0, 0, MeshTopology.Triangles),
                        MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
                }

                if (renderer is SkinnedMeshRenderer skinned)
                    skinned.sharedMesh = mesh;
                else
                    renderer.GetComponent<MeshFilter>().sharedMesh = mesh;

                if (EnablePartBindingLogs)
                    Debug.Log($"[CharLoader] Removed FakeShadow hair submesh: renderer={renderer.name}, " +
                              $"slots={string.Join(",", realShadowSlots)}, triangles={removedIndices / 3}");
            }
            catch (System.Exception ex)
            {
                Object.Destroy(mesh);
                Debug.LogWarning($"[CharLoader] Could not remove FakeShadow submesh from '{renderer.name}': {ex.Message}");
            }
        }
    }

    private Material MigrateMaterial(Material src, Shader newShader)
    {
        if (src == null || newShader == null)
            return src;

        var cacheKey = src.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture) + ">" +
                       newShader.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_materialMigrationCache.TryGetValue(cacheKey, out var cached) && cached != null)
            return cached;

        var savedTex = new Dictionary<string, Texture>();
        foreach (var prop in src.GetTexturePropertyNames())
        {
            var tex = src.GetTexture(prop);
            if (tex != null) savedTex[prop] = tex;
        }

        var savedColors = new Dictionary<string, Color>();
        for (int si = 0; si < src.shader.GetPropertyCount(); si++)
        {
            if (src.shader.GetPropertyType(si) == ShaderPropertyType.Color)
            {
                var propName = src.shader.GetPropertyName(si);
                savedColors[propName] = src.GetColor(propName);
            }
        }

        var savedFloats = new Dictionary<string, float>();
        for (int si = 0; si < src.shader.GetPropertyCount(); si++)
        {
            var propType = src.shader.GetPropertyType(si);
            if (propType == ShaderPropertyType.Float || propType == ShaderPropertyType.Range)
            {
                var propName = src.shader.GetPropertyName(si);
                savedFloats[propName] = src.GetFloat(propName);
            }
        }

        Vector4 mainST = src.HasProperty("_MainTex_ST") ? src.GetVector("_MainTex_ST") : new Vector4(1, 1, 0, 0);
        if (!src.HasProperty("_MainTex_ST") && src.HasProperty("_BaseMap_ST"))
            mainST = src.GetVector("_BaseMap_ST");

        var dst = new Material(newShader);
        dst.name = src.name;
        dst.renderQueue = src.renderQueue;

        RemapTextures(src, savedTex, dst);
        RemapColors(savedColors, dst);
        TryApplyPrecompiledMaterialTextures(src, dst);
        TryApplyExactCatalogMainTexture(src, dst);
        TryApplyExactCatalogEffectTextures(src, dst);
        ApplyNoMainTextureFallbacks(src, savedTex, savedColors, dst);

        foreach (var kv in savedFloats)
        {
            if (dst.HasProperty(kv.Key))
                dst.SetFloat(kv.Key, kv.Value);
        }

        if (dst.HasProperty("_MainTex_ST"))
            dst.SetVector("_MainTex_ST", mainST);
        if (dst.HasProperty("_BaseMap_ST"))
            dst.SetVector("_BaseMap_ST", mainST);

        FixFaceMaterialDefaults(src, dst);
        FixToonMaterialDefaults(src, dst);

        if (EnableVerboseMaterialMigrationLogs)
            Debug.Log($"[CharLoader] Migrated '{src.name}': {src.shader.name} -> {newShader.name}");
        _materialMigrationCache[cacheKey] = dst;
        return dst;
    }

    private Material MigrateMaterialFastPreview(Material src, Shader newShader)
    {
        if (src == null || newShader == null)
            return src;

        var cacheKey = "fast:" + src.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture) + ">" +
                       newShader.GetInstanceID().ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (_materialMigrationCache.TryGetValue(cacheKey, out var cached) && cached != null)
            return cached;

        var savedTex = new Dictionary<string, Texture>();
        foreach (var prop in src.GetTexturePropertyNames())
        {
            var tex = src.GetTexture(prop);
            if (tex != null) savedTex[prop] = tex;
        }

        var savedColors = new Dictionary<string, Color>();
        for (int si = 0; si < src.shader.GetPropertyCount(); si++)
        {
            if (src.shader.GetPropertyType(si) == ShaderPropertyType.Color)
            {
                var propName = src.shader.GetPropertyName(si);
                savedColors[propName] = src.GetColor(propName);
            }
        }

        var savedFloats = new Dictionary<string, float>();
        for (int si = 0; si < src.shader.GetPropertyCount(); si++)
        {
            var propType = src.shader.GetPropertyType(si);
            if (propType == ShaderPropertyType.Float || propType == ShaderPropertyType.Range)
            {
                var propName = src.shader.GetPropertyName(si);
                savedFloats[propName] = src.GetFloat(propName);
            }
        }

        Vector4 mainST = src.HasProperty("_MainTex_ST") ? src.GetVector("_MainTex_ST") : new Vector4(1, 1, 0, 0);
        if (!src.HasProperty("_MainTex_ST") && src.HasProperty("_BaseMap_ST"))
            mainST = src.GetVector("_BaseMap_ST");

        var dst = new Material(newShader);
        dst.name = src.name;
        dst.renderQueue = src.renderQueue;

        RemapTextures(src, savedTex, dst);
        RemapColors(savedColors, dst);
        TryApplyPrecompiledMaterialTextures(src, dst);
        TryApplyExactCatalogMainTexture(src, dst);
        ApplyNoMainTextureFallbacks(src, savedTex, savedColors, dst);

        foreach (var kv in savedFloats)
        {
            if (dst.HasProperty(kv.Key))
                dst.SetFloat(kv.Key, kv.Value);
        }

        if (dst.HasProperty("_MainTex_ST"))
            dst.SetVector("_MainTex_ST", mainST);
        if (dst.HasProperty("_BaseMap_ST"))
            dst.SetVector("_BaseMap_ST", mainST);

        FixFaceMaterialDefaults(src, dst);
        FixToonMaterialDefaults(src, dst);

        _materialMigrationCache[cacheKey] = dst;
        return dst;
    }

    private void FixToonMaterialDefaults(Material src, Material dst)
    {
        if (dst == null || dst.shader == null) return;
        var shaderName = dst.shader.name;
        if (shaderName != "Prism/Toon" && shaderName != "Prism/Hair") return;
        var materialName = src != null ? src.name ?? "" : "";
        var isSkin = IsBodySkinMaterial(materialName);
        var useGameMaterialColorBase = ShouldUseGameMaterialColorBase(src) && !HasUsableBaseTexture(dst);

        if (dst.HasProperty("_NprStrength") && !src.HasProperty("_NprStrength"))
            dst.SetFloat("_NprStrength", 1f);
        if (dst.HasProperty("_ShadowSmooth") && !src.HasProperty("_ShadowSmooth"))
            dst.SetFloat("_ShadowSmooth", 0.01f);
        if (dst.HasProperty("_ShadowStrength") && (!src.HasProperty("_ShadowStrength") || src.GetFloat("_ShadowStrength") < 0.65f))
            dst.SetFloat("_ShadowStrength", shaderName == "Prism/Hair" ? 0.82f : (isSkin ? 0.58f : 0.8f));
        if (dst.HasProperty("_AmbientFloor"))
            dst.SetFloat("_AmbientFloor", shaderName == "Prism/Hair" ? 0.16f : (isSkin ? 0.20f : 0.12f));
        if (dst.HasProperty("_ShadeEffect") && (!src.HasProperty("_ShadeEffect") || src.GetFloat("_ShadeEffect") < 0.35f))
            dst.SetFloat("_ShadeEffect", isSkin ? 0.30f : 0.45f);
        if (dst.HasProperty("_LightInfluence") && !src.HasProperty("_LightInfluence"))
        {
            var materialNameLower = materialName.ToLowerInvariant();
            var lightInfluence = shaderName == "Prism/Hair" ? 0.72f :
                (isSkin ? 0.32f :
                 (materialNameLower.Contains("dress") || materialNameLower.Contains("cloth") || materialNameLower.Contains("skirt") ? 0.48f : 0.42f));
            dst.SetFloat("_LightInfluence", lightInfluence);
        }
        if (dst.HasProperty("_GameColorStrength"))
            dst.SetFloat("_GameColorStrength", useGameMaterialColorBase ? 0.96f : (isSkin ? 0.74f : 0.88f));
        if (dst.HasProperty("_GameShadowLift"))
            dst.SetFloat("_GameShadowLift", useGameMaterialColorBase ? 0.08f : (isSkin ? 0.34f : 0.18f));
        if (dst.HasProperty("_GameSaturation"))
            dst.SetFloat("_GameSaturation", useGameMaterialColorBase ? 1.28f : (isSkin ? 0.98f : 1.12f));
        if (dst.HasProperty("_GameUseMaterialColorBase"))
            dst.SetFloat("_GameUseMaterialColorBase", useGameMaterialColorBase ? 1f : 0f);
        if (useGameMaterialColorBase)
        {
            if (dst.HasProperty("_SpecularIntensity"))
                dst.SetFloat("_SpecularIntensity", Mathf.Max(dst.GetFloat("_SpecularIntensity"), 1.35f));
            if (dst.HasProperty("_RimIntensity"))
                dst.SetFloat("_RimIntensity", Mathf.Max(dst.GetFloat("_RimIntensity"), 0.85f));
            if (dst.HasProperty("_RimPower"))
                dst.SetFloat("_RimPower", Mathf.Min(dst.GetFloat("_RimPower"), 2.4f));
            if (dst.HasProperty("_ShadowStrength"))
                dst.SetFloat("_ShadowStrength", Mathf.Max(dst.GetFloat("_ShadowStrength"), 0.72f));
            // Viewer policy: no outline / 描边 (keep width at 0 even on toon mats).
            if (dst.HasProperty("_OutlineWidth"))
                dst.SetFloat("_OutlineWidth", 0f);
        }
        if (isSkin)
        {
            if (HasUsableBaseTexture(dst))
                ApplyNativeSkinTextureColors(dst);
            else
                ApplyPreviewSkinDefaults(dst);
        }
    }

    private void LogMaterialRestoreDiagnostics(GameObject root, string label)
    {
        if (!EnableMaterialSummaryLogs || root == null || _materialRestoreDiagnosticLines >= 48)
            return;

        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null)
                continue;

            var mats = renderer.sharedMaterials;
            if (mats == null)
                continue;

            for (int i = 0; i < mats.Length && _materialRestoreDiagnosticLines < 48; i++)
            {
                var mat = mats[i];
                if (mat == null)
                    continue;

                var main = GetMaterialTextureName(mat, "_MainTex");
                var mask = GetMaterialTextureName(mat, "_MaskTex");
                var blend = GetMaterialTextureName(mat, "_BlendTex");
                var shade = GetMaterialTextureName(mat, "_ShadeTex");
                var spec = GetMaterialTextureName(mat, "_SpecularMap");
                var rim = GetMaterialTextureName(mat, "_RimEffectTex");
                var baseTex = GetMaterialTextureName(mat, "_BaseTex");
                var irisTex = GetMaterialTextureName(mat, "_IrisTex");
                var highTex = GetMaterialTextureName(mat, "_HighLightTex");
                var plxTex = GetMaterialTextureName(mat, "_ParallaxMap");
                var gameColorBase = GetMaterialFloatName(mat, "_GameUseMaterialColorBase");
                var dark = GetMaterialColorName(mat, "_DarkColor");
                var bright = GetMaterialColorName(mat, "_BrightColor");
                var specIntensity = GetMaterialFloatName(mat, "_SpecularIntensity");
                var rimIntensity = GetMaterialFloatName(mat, "_RimIntensity");
                var colorStrength = GetMaterialFloatName(mat, "_GameColorStrength");
                var shader = mat.shader != null ? mat.shader.name : "NULL";
                Debug.Log($"[CharLoader][MatRestore] {label}/{renderer.gameObject.name}[{i}] mat={mat.name}, shader={shader}, main={main}, base={baseTex}, iris={irisTex}, high={highTex}, plx={plxTex}, mask={mask}, blend={blend}, shade={shade}, spec={spec}, rim={rim}, gameColorBase={gameColorBase}, dark={dark}, bright={bright}, specI={specIntensity}, rimI={rimIntensity}, gameColor={colorStrength}");
                _materialRestoreDiagnosticLines++;
            }
        }
    }

    private void DumpHeadEyeRuntimeBinding(GameObject root, string label)
    {
        if (!EnableFaceBoneDiagnostics || root == null)
            return;

        // Fresh dump each LoadHead / ReattachHead so body MatRestore cannot
        // starve the eye lines we need for iris debugging.
        _headEyeRuntimeDiagnosticLines = 0;

        // Include reparented face bones under body Head even if they left the head part.
        var searchRoots = new System.Collections.Generic.List<Transform>();
        if (root != null) searchRoots.Add(root.transform);
        if (_reparentedFaceBoneRoot != null && !searchRoots.Contains(_reparentedFaceBoneRoot))
            searchRoots.Add(_reparentedFaceBoneRoot);
        if (_boneMap != null && _boneMap.TryGetValue("Head", out var bodyHead) && bodyHead != null && !searchRoots.Contains(bodyHead))
            searchRoots.Add(bodyHead);

        var seen = new System.Collections.Generic.HashSet<int>();
        var smrs = new System.Collections.Generic.List<SkinnedMeshRenderer>();
        foreach (var searchRoot in searchRoots)
        {
            if (searchRoot == null) continue;
            foreach (var smr in searchRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || smr.sharedMesh == null)
                    continue;
                if (!seen.Add(smr.GetInstanceID()))
                    continue;
                smrs.Add(smr);
            }
        }

        // Prefer eyesclera / EyeBall first so irisUV always shows up in F1.
        smrs.Sort((a, b) => GetEyeBindPriority(a).CompareTo(GetEyeBindPriority(b)));

        foreach (var smr in smrs)
        {
            var key = BuildMaterialKey(smr, smr.sharedMaterial);
            if (!key.Contains("eye") && !key.Contains("iris") && !key.Contains("brow") && !key.Contains("lash") &&
                !key.Contains("face") && !key.Contains("cheek") && !key.Contains("mouth"))
                continue;

            var mat = smr.sharedMaterial;
            var shader = mat != null && mat.shader != null ? mat.shader.name : "NULL";
            var matName = mat != null ? mat.name : "NULL";
            var bone0 = smr.bones != null && smr.bones.Length > 0 ? smr.bones[0] : null;
            var rootBone = smr.rootBone;
            var bounds = smr.bounds;
            var localFollower = root != null ? root.GetComponent<PrismFaceBoneFollower>() : null;
            var pathRoot = _modelRoot != null ? _modelRoot.transform : root.transform;
            Debug.Log(
                $"[CharLoader][EyeBind] {label}/{GetTransformPath(smr.transform, pathRoot)} " +
                $"mesh={smr.sharedMesh.name}, mat={matName}, shader={shader}, " +
                $"rootBone={(rootBone != null ? GetTransformPath(rootBone, pathRoot) : "NULL")} " +
                $"rootWorld={(rootBone != null ? rootBone.position.ToString("F4") : "NULL")}, " +
                $"bone0={(bone0 != null ? GetTransformPath(bone0, pathRoot) : "NULL")} " +
                $"bone0World={(bone0 != null ? bone0.position.ToString("F4") : "NULL")}, " +
                $"boundsCenter={bounds.center.ToString("F4")}, boundsSize={bounds.size.ToString("F4")}, " +
                $"follower={(localFollower != null && localFollower.enabled ? "on" : "off")}, " +
                $"base={GetMaterialTextureName(mat, "_BaseTex")}, iris={GetMaterialTextureName(mat, "_IrisTex")}, high={GetMaterialTextureName(mat, "_HighLightTex")}, main={GetMaterialTextureName(mat, "_MainTex")}, " +
                $"irisUV={(mat != null && mat.HasProperty("_IrisUV") ? mat.GetVector("_IrisUV").ToString("F3") : "-")}, flip={(mat != null && mat.HasProperty("_Flip") ? mat.GetFloat("_Flip").ToString("F1") : "-")}");
            _headEyeRuntimeDiagnosticLines++;
            if (_headEyeRuntimeDiagnosticLines >= 24)
                return;
        }
    }

    private static int GetEyeBindPriority(SkinnedMeshRenderer smr)
    {
        if (smr == null) return 50;
        var key = (smr.gameObject != null ? smr.gameObject.name : "") + " " +
                  (smr.sharedMaterial != null ? smr.sharedMaterial.name : "");
        key = key.ToLowerInvariant();
        if (key.Contains("eyesclera") || key.Contains("m_eye_l") || key.Contains("m_eye_r") || key.Contains("eyeball"))
            return 0;
        if (key.Contains("eye") || key.Contains("iris") || key.Contains("pupil"))
            return 1;
        if (key.Contains("brow") || key.Contains("lash"))
            return 2;
        return 10;
    }

    private static string GetMaterialTextureName(Material mat, string prop)
    {
        if (mat == null || string.IsNullOrEmpty(prop) || !mat.HasProperty(prop))
            return "-";

        var tex = mat.GetTexture(prop);
        if (tex == null)
            return "NULL";

        var suffix = IsPlaceholderTexture(tex) ? "/placeholder" : "";
        return tex.name + suffix;
    }

    private static string GetMaterialFloatName(Material mat, string prop)
    {
        if (mat == null || string.IsNullOrEmpty(prop) || !mat.HasProperty(prop))
            return "-";
        return mat.GetFloat(prop).ToString("G4", System.Globalization.CultureInfo.InvariantCulture);
    }

    private static string GetMaterialColorName(Material mat, string prop)
    {
        if (mat == null || string.IsNullOrEmpty(prop) || !mat.HasProperty(prop))
            return "-";
        var c = mat.GetColor(prop);
        return ColorToLog(c);
    }

    private static Shader FindSceneTextureShader()
    {
        return FindFirstSupportedShader(
            "Prism/ScenePreview",
            "Unlit/Texture",
            "Universal Render Pipeline/Unlit",
            "Universal Render Pipeline/Lit",
            "Standard");
    }

    private static Shader FindFirstSupportedShader(params string[] names)
    {
        if (names != null)
        {
            foreach (var name in names)
            {
                if (string.IsNullOrEmpty(name))
                    continue;
                // Custom shaders are often stripped from Player builds unless a
                // Resources material pins them. Always prefer pinned shader refs.
                if (name.StartsWith("Prism/", System.StringComparison.Ordinal))
                {
                    var pinned = PrismShaderBootstrap.GetPinnedShader(name);
                    if (pinned != null && pinned.isSupported)
                        return pinned;
                }
                var shader = Shader.Find(name);
                if (shader != null && shader.isSupported)
                    return shader;
            }
        }

        var fallbackPinned = PrismShaderBootstrap.ViewerUnlitShader;
        if (fallbackPinned != null && fallbackPinned.isSupported)
            return fallbackPinned;
        return null;
    }

    private static string StripPreviewMaterialSuffix(string name, string suffix)
    {
        if (string.IsNullOrEmpty(name))
            return "PreviewMaterial";

        var result = name;
        while (result.EndsWith(suffix, System.StringComparison.OrdinalIgnoreCase))
            result = result.Substring(0, result.Length - suffix.Length);

        return string.IsNullOrEmpty(result) ? "PreviewMaterial" : result;
    }

    private static void ConfigureOpaquePreviewMaterial(Material material, Color color, Texture texture = null)
    {
        if (material == null) return;

        material.renderQueue = 2000;
        material.SetOverrideTag("RenderType", "Opaque");
        material.SetOverrideTag("Queue", "Geometry");
        if (material.HasProperty("_Surface")) material.SetFloat("_Surface", 0f);
        if (material.HasProperty("_ZWrite")) material.SetFloat("_ZWrite", 1f);
        if (material.HasProperty("_ZTest")) material.SetFloat("_ZTest", (float)UnityEngine.Rendering.CompareFunction.LessEqual);
        if (material.HasProperty("_Cull")) material.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
        if (material.HasProperty("_AlphaClip")) material.SetFloat("_AlphaClip", 0f);
        if (material.HasProperty("_Blend")) material.SetFloat("_Blend", 0f);
        if (material.HasProperty("_SrcBlend")) material.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.One);
        if (material.HasProperty("_DstBlend")) material.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.Zero);
        if (material.HasProperty("_SrcBlendAlpha")) material.SetFloat("_SrcBlendAlpha", (float)UnityEngine.Rendering.BlendMode.One);
        if (material.HasProperty("_DstBlendAlpha")) material.SetFloat("_DstBlendAlpha", (float)UnityEngine.Rendering.BlendMode.Zero);
        if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
        if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        if (material.HasProperty("_EmissionColor"))
        {
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", color * 1.25f);
        }
        if (texture != null)
        {
            if (material.HasProperty("_BaseMap")) material.SetTexture("_BaseMap", texture);
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
            material.mainTexture = texture;
        }
        if (material.HasProperty("_Cutoff")) material.SetFloat("_Cutoff", 0.01f);
    }

    private void ForceScenePreviewMaterials(GameObject root)
    {
        if (root == null) return;

        var shader = PrismShaderBootstrap.ScenePreviewShader;
        if (shader == null || !shader.isSupported)
            throw new System.InvalidOperationException("The scene preview shader is unavailable.");

        var bindings = root.GetComponent<PrismSceneMaterialBindings>() ?? root.AddComponent<PrismSceneMaterialBindings>();
        int replaced = 0;
        int textured = 0;
        int hiddenOverlays = 0;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (IsLikelyBlackOverlayRenderer(renderer))
            {
                renderer.enabled = false;
                hiddenOverlays++;
                Debug.Log($"[CharLoader][SCENE_HIDE] overlay path={GetTransformPath(renderer.transform, root.transform)} mats={GetRendererMaterialSummary(renderer)} bounds={renderer.bounds}");
                continue;
            }

            var mats = renderer.sharedMaterials;
            if (mats == null || mats.Length == 0)
                continue;

            var changed = false;
            for (int i = 0; i < mats.Length; i++)
            {
                var src = mats[i];
                if (src == null)
                    continue;

                if (IsAppliedMoviePreviewMaterial(src))
                    continue;

                // Use the exact serialized material on this renderer, not the
                // first catalog entry with the same name in another scene.
                var original = bindings.GetSource(src);
                var preview = bindings.GetPreview(original, shader);
                if (preview.mainTexture != null) textured++;
                if (src != preview)
                {
                    mats[i] = preview;
                    changed = true;
                    replaced++;
                }
            }

            if (changed)
                renderer.sharedMaterials = mats;
        }

        Debug.Log($"[CharLoader][SceneMaterialPreview] replaced={replaced}, texturedSlots={textured}, hiddenOverlays={hiddenOverlays}");
    }

    static void DumpLargestSceneRenderers(GameObject root, int limit)
    {
        if (root == null) return;

        var items = new List<(Renderer renderer, float score)>();
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null) continue;
            var size = renderer.bounds.size;
            var score = Mathf.Abs(size.x * size.y) + Mathf.Abs(size.x * size.z) + Mathf.Abs(size.y * size.z);
            items.Add((renderer, score));
        }

        items.Sort((a, b) => b.score.CompareTo(a.score));
        var count = Mathf.Min(limit, items.Count);
        Debug.Log($"[CharLoader][SCENE_RENDERERS] total={items.Count}, showing={count}");
        for (int i = 0; i < count; i++)
        {
            var r = items[i].renderer;
            Debug.Log($"[CharLoader][SCENE_RENDERER] #{i} enabled={r.enabled}, active={r.gameObject.activeInHierarchy}, score={items[i].score:0.00}, path={GetTransformPath(r.transform, root.transform)}, bounds={r.bounds}, mats={GetRendererMaterialSummary(r)}");
        }
    }

    static string GetRendererMaterialSummary(Renderer renderer)
    {
        if (renderer == null || renderer.sharedMaterials == null)
            return "";

        var parts = new List<string>();
        foreach (var mat in renderer.sharedMaterials)
        {
            if (mat == null)
            {
                parts.Add("<null>");
                continue;
            }

            var color = Color.clear;
            if (mat.HasProperty("_BaseColor")) color = mat.GetColor("_BaseColor");
            else if (mat.HasProperty("_Color")) color = mat.GetColor("_Color");
            var tex = "";
            if (mat.HasProperty("_BaseMap") && mat.GetTexture("_BaseMap") != null)
                tex = mat.GetTexture("_BaseMap").name;
            else if (mat.HasProperty("_MainTex") && mat.GetTexture("_MainTex") != null)
                tex = mat.GetTexture("_MainTex").name;
            parts.Add($"{mat.name}|{(mat.shader != null ? mat.shader.name : "<shader>")}|c=({color.r:0.00},{color.g:0.00},{color.b:0.00},{color.a:0.00})|tex={tex}");
        }
        return string.Join("; ", parts);
    }

    static bool IsLikelyBlackOverlayRenderer(Renderer renderer)
    {
        if (renderer == null) return false;

        var text = renderer.name + " " + GetTransformPath(renderer.transform, null);
        foreach (var mat in renderer.sharedMaterials)
        {
            if (mat == null) continue;
            text += " " + mat.name + " " + (mat.shader != null ? mat.shader.name : "");
        }

        var lower = text.ToLowerInvariant();
        return lower.Contains("fade") ||
               lower.Contains("blackout") ||
               lower.Contains("black_fade") ||
               lower.Contains("blackfade") ||
               lower.Contains("overlay_black") ||
               lower.Contains("mask") ||
               lower.Contains("wipe") ||
               lower.Contains("curtain") ||
               lower.Contains("vignette");
    }

    private static Color PickVisibleSceneColor(Material material, bool hasTexture)
    {
        var color = Color.white;
        if (material != null)
        {
            if (material.HasProperty("_BaseColor")) color = material.GetColor("_BaseColor");
            else if (material.HasProperty("_Color")) color = material.GetColor("_Color");
        }

        var brightness = (color.r + color.g + color.b) / 3f;
        if (color.a <= 0.02f)
            color.a = 1f;

        if (hasTexture)
        {
            if (brightness < 0.18f)
                color = Color.white;
        }
        else if (brightness < 0.18f)
        {
            color = new Color(0.72f, 0.72f, 0.72f, 1f);
        }

        return color;
    }

    private void FixFaceMaterialDefaults(Material src, Material dst)
    {
        var key = (src != null ? src.name : "").ToLowerInvariant();
        var isEyeBall = IsEyeBallMaterialKey(key);
        if (dst == null || dst.shader == null) return;
        if (dst.shader.name == "Prism/EyeBall")
        {
            // Match game Anim2D3D/EyeBall defaults: queue Geometry+11, ZWrite on.
            // Keep authored blend factors (raw materials use SrcAlpha/OneMinusSrcAlpha).
            dst.renderQueue = 2011;
            dst.SetOverrideTag("RenderType", "Opaque");
            if (dst.HasProperty("_ZWrite"))
                dst.SetFloat("_ZWrite", 1f);
            if (dst.HasProperty("_Cull"))
                dst.SetFloat("_Cull", (float)UnityEngine.Rendering.CullMode.Back);
            if (dst.HasProperty("_Color"))
                dst.SetColor("_Color", Color.white);
            // Mesh-aware rest UV is applied later from the eyesclera SMR.
            ApplyEyeBallRestParameters(dst, src != null ? src.name : dst.name, null);
            return;
        }

        if (dst.shader.name != "Prism/Face") return;
        var usesUmaFaceMaps = dst.HasProperty("_UseUmaFaceMaps") && dst.GetFloat("_UseUmaFaceMaps") > 0.5f;
        var isFaceSurface = key.Contains("m_face") || key.Contains("faceline") ||
                            key.Contains("faceop") || key.Contains("cheek");

        if (isEyeBall)
        {
            dst.renderQueue = 3100;
            dst.SetOverrideTag("RenderType", "Transparent");
            if (dst.HasProperty("_ZWrite"))
                dst.SetFloat("_ZWrite", 0f);
            if (dst.HasProperty("_BlendSrcFactor"))
                dst.SetFloat("_BlendSrcFactor", (float)UnityEngine.Rendering.BlendMode.SrcAlpha);
            if (dst.HasProperty("_BlendDstFactor"))
                dst.SetFloat("_BlendDstFactor", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            if (dst.HasProperty("_UseAlphaClip"))
                dst.SetFloat("_UseAlphaClip", 1f);
            if (dst.HasProperty("_Cutoff"))
                dst.SetFloat("_Cutoff", 0.001f);
        }

        if (dst.HasProperty("_BaseColor"))
        {
            var c = dst.GetColor("_BaseColor");
            c.a = 1f;
            if (isFaceSurface && (IsNearlyWhite(c) || IsNearlyBlack(c)))
                c = PreviewSkinColor;
            dst.SetColor("_BaseColor", c);
        }

        if (!usesUmaFaceMaps && dst.HasProperty("_AmbientColor"))
            dst.SetColor("_AmbientColor", new Color(1.0f, 0.91f, 0.84f, 1f));
        if (!usesUmaFaceMaps && dst.HasProperty("_LightInfluence"))
            dst.SetFloat("_LightInfluence", 0.10f);

        if (!dst.HasProperty("_Cutoff") || isEyeBall) return;

        if (key.Contains("m_face") || key.Contains("faceline"))
            dst.SetFloat("_Cutoff", 0f);
        else
            dst.SetFloat("_Cutoff", 0.05f);
    }

    // Runtime Frida (Material.SetVector id=1341 == _IrisUV):
    //   writes exactly the EyeController field: [x,0,x,0], |x|≈0.04..0.05.
    //   setEyeBall: mat.SetVector(_IrisUV, iris) + mat.SetFloat(_Flip, flip).
    //   OutUvConst=10 hides iris (removeEyeIris / removeHighLight paths).
    //   Viewer rest without live tables: (0,0,0,0) + Flip=0.
    private void ApplyEyeBallRestParameters(Material mat, string materialName = null, Mesh mesh = null)
    {
        if (mat == null)
            return;
        var key = (materialName ?? mat.name ?? "").ToLowerInvariant();
        bool isEye =
            (mat.shader != null && mat.shader.name.IndexOf("EyeBall", System.StringComparison.OrdinalIgnoreCase) >= 0) ||
            IsEyeBallMaterialKey(key) ||
            key.Contains("eyesclera");
        if (!isEye)
            return;

        // Rest without live gaze tables: authored default offset zero.
        // Do NOT invent mesh-box→atlas scale into _IrisUV; that contradicts runtime.
        if (mat.HasProperty("_IrisUV"))
            mat.SetVector("_IrisUV", Vector4.zero);

        ClampEyeBallTextureWrap(mat, "_IrisTex");
        ClampEyeBallTextureWrap(mat, "_HighLightTex");
        ClampEyeBallTextureWrap(mat, "_BaseTex");
        ClampEyeBallTextureWrap(mat, "_ParallaxMap");

        // Keep ST at identity; mesh UV already covers the iris atlas content.
        // Clamp (not Repeat): out-of-range UV hits transparent pad and must
        // not wrap a second iris onto the sclera rim.
        if (mat.HasProperty("_IrisTex"))
        {
            mat.SetTextureScale("_IrisTex", Vector2.one);
            mat.SetTextureOffset("_IrisTex", Vector2.zero);
        }
        if (mat.HasProperty("_HighLightTex"))
        {
            mat.SetTextureScale("_HighLightTex", Vector2.one);
            mat.SetTextureOffset("_HighLightTex", Vector2.zero);
        }
        if (mat.HasProperty("_BaseTex"))
        {
            mat.SetTextureScale("_BaseTex", Vector2.one);
            mat.SetTextureOffset("_BaseTex", Vector2.zero);
        }

        // Costume iris maps often store a big opaque white specular blob.
        // Ensure highlight influence stays modest so it cannot bleach the eye.
        if (mat.HasProperty("_HighlightLightInfluence"))
        {
            var hi = mat.GetFloat("_HighlightLightInfluence");
            if (float.IsNaN(hi) || hi < 0f || hi > 0.55f)
                mat.SetFloat("_HighlightLightInfluence", 0.35f);
        }
        if (mat.HasProperty("_RaiseBaseLightInfluence"))
        {
            var baseInf = mat.GetFloat("_RaiseBaseLightInfluence");
            if (float.IsNaN(baseInf) || baseInf < 0f)
                mat.SetFloat("_RaiseBaseLightInfluence", 0.08f);
        }

        if (mat.HasProperty("_Flip"))
        {
            // Authored head materials ship _Flip=0 for both eyes. Mesh UVs are
            // already mirrored for R, so do not force a runtime flip here.
            var flip = mat.GetFloat("_Flip");
            if (float.IsNaN(flip) || flip < 0f || flip > 1f)
                mat.SetFloat("_Flip", 0f);
        }

        if (mat.HasProperty("_Color"))
        {
            var col = mat.GetColor("_Color");
            if (col.a < 0.99f || (col.r + col.g + col.b) < 0.05f)
                mat.SetColor("_Color", Color.white);
        }

        if (mat.HasProperty("_UseParallaxMap"))
            mat.SetFloat("_UseParallaxMap", 0f);
        // Costume eyes can be authored as a sprite sheet. Keep the original
        // enable flag and grid parameters together with that iris texture.
    }

    private static readonly string[] EquippedEyeTextures =
        { "_BaseTex", "_IrisTex", "_HighLightTex", "_EmissionMap" };
    private static readonly string[] EquippedEyeFloats =
        { "_UseSpriteAnimation", "_Columns", "_Rows", "_Speed", "_ZBias", "_GlowInDarkness" };

    void ApplyEquippedEyeInputs(Material destination, Material baseEye)
    {
        if (destination == null || baseEye == null || destination.shader == null ||
            destination.shader.name != "Prism/EyeBall")
            return;
        var side = GetCanonicalEyeMaterialName(baseEye.name);
        if (side == null) return;

        Material authored = null;
        if (!string.IsNullOrEmpty(_currentBodyDressId))
        {
            _catalogMaterialCache.TryGetValue(side + "_" + _currentBodyDressId, out authored);
            // Existing game-catalog convention: when only an L material is
            // authored, both eyes share its optical inputs. Keep R's own flip.
            if (authored == null && side == "M_eye_R")
                _catalogMaterialCache.TryGetValue("M_eye_L_" + _currentBodyDressId, out authored);
            if (authored != null && !HasUsableTexture(authored, "_IrisTex"))
                authored = null;
        }

        var source = authored ?? baseEye;
        // Don't overwrite indexed inputs with an unloaded/stripped base mat.
        if (!HasUsableTexture(source, "_IrisTex")) return;
        foreach (var property in EquippedEyeTextures)
        {
            if (!source.HasProperty(property)) continue;
            // Null is meaningful for emission: unequipping a glowing dress must
            // clear the previous texture, not leave half of its material behind.
            var texture = source.GetTexture(property);
            if (property != "_EmissionMap" && IsPlaceholderTexture(texture)) continue;
            destination.SetTexture(property, texture);
        }
        foreach (var property in EquippedEyeFloats)
            if (source.HasProperty(property)) destination.SetFloat(property, source.GetFloat(property));
        if (source.HasProperty("_EmissionColor")) destination.SetColor("_EmissionColor", source.GetColor("_EmissionColor"));
        if (source.HasProperty("_Color")) destination.SetColor("_Color", source.GetColor("_Color"));
        var flipSource = GetCanonicalEyeMaterialName(source.name) == side ? source : baseEye;
        if (flipSource.HasProperty("_Flip")) destination.SetFloat("_Flip", flipSource.GetFloat("_Flip"));
    }

    private static void ClampEyeBallTextureWrap(Material mat, string prop)
    {
        if (mat == null || string.IsNullOrEmpty(prop) || !mat.HasProperty(prop))
            return;
        if (mat.GetTexture(prop) is Texture2D tex2D)
            tex2D.wrapMode = TextureWrapMode.Clamp;
    }

    private static bool IsEyeBallMaterialKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        return key.Contains("m_eye_l") ||
               key.Contains("m_eye_r") ||
               key.Contains("eyesclera") ||
               key.Contains("eyeball") ||
               key.Contains("eyepattern") ||
               key.Contains("iris") ||
               key.Contains("pupil");
    }

    private static readonly Color PreviewSkinColor = new(1.0f, 0.78f, 0.66f, 1f);
    private static readonly Color PreviewSkinShadowColor = new(0.72f, 0.46f, 0.42f, 1f);
    private static readonly Color PreviewSkinDarkColor = new(0.68f, 0.46f, 0.42f, 1f);
    private static readonly Color PreviewSkinBrightColor = new(1.0f, 0.90f, 0.82f, 1f);

    private static void ApplyPreviewSkinDefaults(Material material)
    {
        if (material == null)
            return;

        if (material.HasProperty("_BaseColor"))
        {
            var color = material.GetColor("_BaseColor");
            if (IsNearlyWhite(color) || IsNearlyBlack(color))
                material.SetColor("_BaseColor", PreviewSkinColor);
        }
        if (material.HasProperty("_Color"))
        {
            var color = material.GetColor("_Color");
            if (IsNearlyWhite(color) || IsNearlyBlack(color))
                material.SetColor("_Color", PreviewSkinColor);
        }
        if (material.HasProperty("_ShadowColor"))
            material.SetColor("_ShadowColor", PreviewSkinShadowColor);
        if (material.HasProperty("_DarkColor"))
            material.SetColor("_DarkColor", PreviewSkinDarkColor);
        if (material.HasProperty("_BrightColor"))
            material.SetColor("_BrightColor", PreviewSkinBrightColor);
        if (material.HasProperty("_AmbientColor"))
            material.SetColor("_AmbientColor", new Color(1.0f, 0.90f, 0.84f, 1f));
        if (material.HasProperty("_SpecularIntensity"))
            material.SetFloat("_SpecularIntensity", 0.12f);
        if (material.HasProperty("_RimIntensity"))
            material.SetFloat("_RimIntensity", 0.05f);
    }

    private static bool IsNearlyWhite(Color color)
    {
        return color.a > 0.01f && color.r > 0.92f && color.g > 0.92f && color.b > 0.92f;
    }

    private static bool IsNearlyBlack(Color color)
    {
        return color.a <= 0.01f || color.r + color.g + color.b < 0.08f;
    }
    private static readonly Dictionary<string, string[]> TexAliasMap = new()
    {
        ["_MainTex"]    = new[] { "_MainTex", "_BaseMap", "_BaseTex", "_Albedo", "_AlbedoTex", "_Diffuse", "_DiffuseTex", "_ColorMap", "_ColorTex", "_BaseColorMap", "_MainTexture", "_Texture", "_Texture2D" },
        ["_BaseMap"]    = new[] { "_BaseMap", "_MainTex", "_BaseTex", "_Albedo", "_AlbedoTex", "_Diffuse", "_DiffuseTex", "_ColorMap", "_ColorTex", "_BaseColorMap", "_MainTexture", "_Texture", "_Texture2D" },
        ["_BaseColor"]  = new[] { "_Color", "_BaseColor", "_MainColor", "_Tint", "_TintColor" },
        ["_BumpMap"]    = new[] { "_BumpMap", "_NormalTex", "_NormalMap", "_Normal", "_NrmMap", "_NrmTex" },
        ["_NormalTex"]  = new[] { "_NormalTex", "_BumpMap", "_NormalMap", "_Normal", "_NrmMap", "_NrmTex" },
        ["_BlendTex"]   = new[] { "_BlendTex", "_BlendMap", "_BlendMask", "_ShadeTex", "_MaskTex" },
        ["_BaseTex"]    = new[] { "_BaseTex", "_BaseMap", "_MainTex", "_MainTexture", "_Texture", "_DiffuseTex", "_ColorTex" },
        ["_IrisTex"]    = new[] { "_IrisTex", "_Iris", "_EyeTex", "_EyeTexture" },
        ["_HighLightTex"] = new[] { "_HighLightTex", "_HighlightTex", "_HighLight", "_Highlight", "_EyeHighlightTex" },
        ["_ShadeTex"]   = new[] { "_ShadeTex", "_RampTex", "_ShadingRamp", "_ToonRamp", "_Ramp" },
        ["_EmissionMap"]= new[] { "_EmissionMap", "_EmitMap", "_EmissiveTex" },
        ["_SpecularMap"]= new[] { "_SpecularMap", "_SpecTex", "_SpecMap", "_SpecularTex" },
        ["_RoughnessMap"]= new[] { "_RoughnessMap", "_RoughnessTex", "_SmoothnessMap", "_SmoothnessTex" },
        ["_MetallicMap"]= new[] { "_MetallicMap", "_MetallicTex", "_MetalMap" },
        ["_RimTex"]     = new[] { "_RimTex", "_RimColorTex", "_FresnelTex" },
        ["_RimEffectTex"] = new[] { "_RimEffectTex", "_RimMask", "_RimEffectMask" },
        ["_MaskTex"]    = new[] { "_MaskTex", "_MaskMap", "_MaskingTex" },
        ["_NoiseTex"]   = new[] { "_NoiseTex", "_NoiseMap" },
        ["_OutlineTex"] = new[] { "_OutlineTex", "_OutlineMap" },
    };

    private void RemapTextures(Material src, Dictionary<string, Texture> saved, Material dst)
    {
        var dstTexProps = dst.GetTexturePropertyNames();

        foreach (var dstProp in dstTexProps)
        {
            if (saved.TryGetValue(dstProp, out var tex))
            {
                if (TrySetRemappedTexture(dst, dstProp, dstProp, tex))
                    continue;
            }

            bool mapped = false;
            if (TexAliasMap.TryGetValue(dstProp, out var aliases))
            {
                foreach (var alias in aliases)
                {
                    if (saved.TryGetValue(alias, out tex))
                    {
                        if (TrySetRemappedTexture(dst, dstProp, alias, tex))
                        {
                            mapped = true;
                            break;
                        }
                    }
                }
                if (mapped) continue;
            }

            var dstKey = StripPrefix(dstProp).ToLower();
            foreach (var kv in saved)
            {
                var srcKey = StripPrefix(kv.Key).ToLower();
                if (srcKey.Contains(dstKey) || dstKey.Contains(srcKey))
                {
                    if (TrySetRemappedTexture(dst, dstProp, kv.Key, kv.Value))
                        break;
                }
            }
        }

        if (dst.HasProperty("_MainTex") && dst.GetTexture("_MainTex") == null)
        {
            if (TryPickMainTexture(src, saved, out var propName, out var mainTex))
            {
                dst.SetTexture("_MainTex", mainTex);
                if (EnableCatalogTextureLogs)
                    Debug.Log($"[CharLoader]   Fallback main texture: '{mainTex.name}' from '{propName}' -> _MainTex for '{src.name}'");
            }
            else if (saved.Count > 0)
            {
                if (EnableCatalogTextureLogs)
                    Debug.LogWarning($"[CharLoader]   No safe _MainTex fallback for '{src.name}' ({saved.Count} texture props).");
            }
        }
    }

    private bool TryPickMainTexture(Material src, Dictionary<string, Texture> saved, out string propName, out Texture texture)
    {
        propName = null;
        texture = null;

        var materialKey = NormalizeTextureKey(src != null ? src.name : "");
        int bestScore = int.MinValue;

        foreach (var kv in saved)
        {
            if (!IsSafeMainTextureFallback(kv.Key, kv.Value))
                continue;

            int score = ScoreMainTextureCandidate(materialKey, kv.Key, kv.Value);
            if (score > bestScore)
            {
                bestScore = score;
                propName = kv.Key;
                texture = kv.Value;
            }
        }

        return texture != null && bestScore > 0;
    }

    private void TryApplyExactCatalogMainTexture(Material src, Material dst)
    {
        if (src == null || dst == null || !dst.HasProperty("_MainTex"))
            return;

        var current = dst.GetTexture("_MainTex");
        var materialName = src.name ?? "";
        var shouldPreferGameColorTexture = IsBodyDressMaterial(materialName);
        if (!shouldPreferGameColorTexture && current != null && !IsPlaceholderTexture(current))
            return;

        foreach (var textureName in BuildExactMainTextureNames(src.name))
        {
            var tex = LoadFastColorCatalogTexture(textureName);
            if (tex == null)
                continue;

            dst.SetTexture("_MainTex", tex);
            if (dst.HasProperty("_BaseMap"))
                dst.SetTexture("_BaseMap", tex);
            if (EnableCatalogTextureLogs)
                Debug.Log($"[CharLoader]   Catalog main texture: '{textureName}' -> _MainTex for '{src.name}'");
            return;
        }
    }

    private void TryApplyPrecompiledMaterialTextures(Material src, Material dst)
    {
        if (src == null || dst == null)
            return;

        EnsureMaterialTextureIndex();
        if (_materialTextureIndex.Count == 0)
            return;

        var materialName = CleanMaterialName(src.name);
        if (string.IsNullOrEmpty(materialName))
            return;

        var preferMain = IsBodyDressMaterial(materialName);
        var eyeMaterial = IsEyeMaterialName(materialName) || (dst.shader != null && dst.shader.name == "Prism/EyeBall");
        var applied = 0;

        foreach (var candidateName in BuildMaterialTextureIndexCandidateNames(materialName))
        {
            if (string.IsNullOrEmpty(candidateName) ||
                !_materialTextureIndex.TryGetValue(candidateName, out var entries) ||
                entries == null || entries.Count == 0)
                continue;

            if (eyeMaterial && IsGenericEyeMaterialCandidate(candidateName) &&
                HasUsableTexture(dst, "_IrisTex"))
            {
                // Raw head materials already carry the character-specific iris
                // (for Fuyuko: 18_eye_col).  The extracted generic M_eye_L/R
                // index points at a shared/default eye color (04_eye_col), so
                // only exact dress-specific entries such as M_eye_L_2220 should
                // replace the authored iris.
                continue;
            }

            foreach (var entry in entries)
            {
                if (entry == null || string.IsNullOrEmpty(entry.Property) || string.IsNullOrEmpty(entry.TextureName) || string.IsNullOrEmpty(entry.Hash))
                    continue;

                var prop = entry.Property;
                var dstProp = prop;
                if (eyeMaterial && dst.HasProperty("_IrisTex") &&
                    (prop == "_MainTex" || prop == "_BaseMap" || prop == "_BaseTex"))
                    dstProp = "_IrisTex";

                if (!dst.HasProperty(dstProp))
                    continue;

                var current = dst.GetTexture(dstProp);
                var isMain = prop == "_MainTex" || prop == "_BaseMap";
                var preferCandidateMain = preferMain || IsEyeMaterialName(candidateName);
                if (current != null && !IsPlaceholderTexture(current) && !(isMain && preferCandidateMain))
                    continue;

                var tex = LoadIndexedTexture(entry.TextureName, entry.Hash);
                if (tex == null)
                    continue;

                TrySetTexture(dst, dstProp, tex);
                if (dst.GetTexture(dstProp) != tex)
                    continue;

                if (dstProp == "_IrisTex")
                {
                    // EyeBall uses _IrisTex for the colored iris/pupil.  The
                    // precompiled index stores costume eye colors under
                    // _MainTex/_BaseMap because those materials are extracted
                    // without the game EyeBall shader metadata.
                    ApplyEyeBallRestParameters(dst, materialName, null);
                }
                else if (prop == "_MainTex" && dst.HasProperty("_BaseMap"))
                    TrySetTexture(dst, "_BaseMap", tex);
                else if (prop == "_BaseMap" && dst.HasProperty("_MainTex"))
                    TrySetTexture(dst, "_MainTex", tex);

                applied++;
            }
        }

        if (applied > 0 && IsBodySkinMaterial(materialName))
            ApplyNativeSkinTextureColors(dst);
    }

    private IEnumerable<string> BuildMaterialTextureIndexCandidateNames(string materialName)
    {
        if (string.IsNullOrEmpty(materialName))
            yield break;

        if (IsEyeMaterialName(materialName) && !string.IsNullOrEmpty(_currentBodyDressId))
        {
            var baseName = GetCanonicalEyeMaterialName(materialName);
            if (!string.IsNullOrEmpty(baseName))
            {
                var exact = baseName + "_" + _currentBodyDressId;
                if (!exact.Equals(materialName, System.StringComparison.OrdinalIgnoreCase))
                    yield return exact;

                // Many PRISM heads only author the left-eye numbered material,
                // then mirror it for the right eye at runtime.
                if (baseName.Equals("M_eye_R", System.StringComparison.OrdinalIgnoreCase))
                    yield return "M_eye_L_" + _currentBodyDressId;
            }
        }

        yield return materialName;
    }

    private static bool IsEyeMaterialName(string materialName)
    {
        if (string.IsNullOrEmpty(materialName)) return false;
        var clean = CleanMaterialName(materialName);
        return clean.Equals("M_eye_L", System.StringComparison.OrdinalIgnoreCase) ||
               clean.Equals("M_eye_R", System.StringComparison.OrdinalIgnoreCase) ||
               clean.StartsWith("M_eye_L_", System.StringComparison.OrdinalIgnoreCase) ||
               clean.StartsWith("M_eye_R_", System.StringComparison.OrdinalIgnoreCase);
    }

    private static string GetCanonicalEyeMaterialName(string materialName)
    {
        if (string.IsNullOrEmpty(materialName)) return null;
        var clean = CleanMaterialName(materialName);
        if (clean.StartsWith("M_eye_L", System.StringComparison.OrdinalIgnoreCase))
            return "M_eye_L";
        if (clean.StartsWith("M_eye_R", System.StringComparison.OrdinalIgnoreCase))
            return "M_eye_R";
        return null;
    }

    private static bool IsGenericEyeMaterialCandidate(string materialName)
    {
        var clean = CleanMaterialName(materialName);
        return clean.Equals("M_eye_L", System.StringComparison.OrdinalIgnoreCase) ||
               clean.Equals("M_eye_R", System.StringComparison.OrdinalIgnoreCase);
    }

    private Texture LoadIndexedTexture(string textureName, string hash)
    {
        if (string.IsNullOrEmpty(textureName) || string.IsNullOrEmpty(hash))
            return null;

        var cacheKey = hash + "\t" + textureName;
        if (_catalogTextureCache.TryGetValue(cacheKey, out var cachedByHash))
            return cachedByHash;
        if (_catalogTextureCache.TryGetValue(textureName, out var cachedByName) && cachedByName != null)
            return cachedByName;

        var bundle = BundleManager.Instance != null ? BundleManager.Instance.LoadWithDeps(hash) : null;
        if (bundle == null)
        {
            _catalogTextureCache[cacheKey] = null;
            return null;
        }

        var tex = bundle.LoadAsset<Texture2D>(textureName);
        if (tex == null)
            tex = LoadTextureByBundlePath(bundle, textureName);

        _catalogTextureCache[cacheKey] = tex;
        _catalogTextureCache[textureName] = tex;
        return tex;
    }

    private void EnsureMaterialTextureIndex()
    {
        if (_materialTextureIndexLoaded)
            return;

        if (_materialTextureIndexWarmup != null && _materialTextureIndexWarmup.IsCompleted)
        {
            if (_materialTextureIndexWarmup.Status == System.Threading.Tasks.TaskStatus.RanToCompletion)
            {
                _materialTextureIndex = _materialTextureIndexWarmup.Result;
                _materialTextureIndexLoaded = true;
                _materialTextureIndexWarmup = null;
                return;
            }
            Debug.LogWarning("[CharLoader] Material texture index background scan failed; using synchronous fallback: " + _materialTextureIndexWarmup.Exception);
            _materialTextureIndexWarmup = null;
        }

        _materialTextureIndexLoaded = true;
        var path = MaterialTextureIndexPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;

        var loaded = 0;
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#") || line.StartsWith("material\t"))
                    continue;

                var cols = line.Split('\t');
                if (cols.Length < 4)
                    continue;

                var materialName = CleanMaterialName(cols[0]);
                var prop = cols[1];
                var textureName = cols[2];
                var hash = cols[3];
                if (string.IsNullOrEmpty(materialName) || string.IsNullOrEmpty(prop) ||
                    string.IsNullOrEmpty(textureName) || string.IsNullOrEmpty(hash))
                    continue;

                if (!_materialTextureIndex.TryGetValue(materialName, out var entries))
                {
                    entries = new List<MaterialTextureIndexEntry>();
                    _materialTextureIndex[materialName] = entries;
                }

                entries.Add(new MaterialTextureIndexEntry(prop, textureName, hash));
                loaded++;
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[CharLoader] Failed to load material texture index: {ex.Message}");
            _materialTextureIndex.Clear();
            return;
        }

        Debug.Log($"[CharLoader] Material texture index loaded: materials={_materialTextureIndex.Count}, entries={loaded}");
    }

    private void BeginMaterialTextureIndexWarmup()
    {
        if (_materialTextureIndexLoaded || _materialTextureIndexWarmup != null)
            return;

        var path = MaterialTextureIndexPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;

        _materialTextureIndexWarmup = System.Threading.Tasks.Task.Run(() => ReadMaterialTextureIndex(path));
    }

    private IEnumerator FinishMaterialTextureIndexWarmup()
    {
        var task = _materialTextureIndexWarmup;
        if (task == null)
            yield break;

        while (!task.IsCompleted)
            yield return null;

        if (_materialTextureIndexWarmup == task)
        {
            if (task.Status == System.Threading.Tasks.TaskStatus.RanToCompletion)
            {
                _materialTextureIndex = task.Result;
                _materialTextureIndexLoaded = true;
                var entries = _materialTextureIndex.Values.Sum(values => values.Count);
                Debug.Log($"[CharLoader] Material texture index ready in background: materials={_materialTextureIndex.Count}, entries={entries}");
            }
            else
            {
                Debug.LogWarning("[CharLoader] Material texture index background scan failed; synchronous fallback remains available: " + task.Exception);
            }
            _materialTextureIndexWarmup = null;
        }
    }

    private static Dictionary<string, List<MaterialTextureIndexEntry>> ReadMaterialTextureIndex(string path)
    {
        var index = new Dictionary<string, List<MaterialTextureIndexEntry>>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#") || line.StartsWith("material\t"))
                continue;

            var cols = line.Split('\t');
            if (cols.Length < 4)
                continue;

            var materialName = CleanMaterialName(cols[0]);
            var prop = cols[1];
            var textureName = cols[2];
            var hash = cols[3];
            if (string.IsNullOrEmpty(materialName) || string.IsNullOrEmpty(prop) ||
                string.IsNullOrEmpty(textureName) || string.IsNullOrEmpty(hash))
                continue;

            if (!index.TryGetValue(materialName, out var entries))
            {
                entries = new List<MaterialTextureIndexEntry>();
                index[materialName] = entries;
            }
            entries.Add(new MaterialTextureIndexEntry(prop, textureName, hash));
        }
        return index;
    }

    private Texture LoadFastColorCatalogTexture(string textureName)
    {
        if (string.IsNullOrEmpty(textureName))
            return null;

        if (_catalogTextureCache.TryGetValue(textureName, out var cachedByName))
            return cachedByName;

        if (!TryFindFastColorTextureHash(textureName, out var hash) || string.IsNullOrEmpty(hash))
        {
            _catalogTextureCache[textureName] = null;
            return null;
        }

        return LoadCatalogTexture(textureName, hash);
    }

    private static bool ShouldUseGameMaterialColorBase(Material src)
    {
        if (src == null || src.shader == null)
            return false;

        var shaderName = src.shader.name ?? "";
        if (!ContainsIgnoreCase(shaderName, "CharacterOutline"))
            return false;

        if (src.HasProperty("_MainTex"))
        {
            var tex = src.GetTexture("_MainTex");
            if (tex != null && !IsPlaceholderTexture(tex))
                return false;
        }

        var name = src.name ?? "";
        if (ContainsIgnoreCase(name, "skin") || ContainsIgnoreCase(name, "face"))
            return false;

        return src.HasProperty("_DarkColor") || src.HasProperty("_BrightColor");
    }

    private void TryApplyExactCatalogEffectTextures(Material src, Material dst)
    {
        if (src == null || dst == null)
            return;

        TryApplyExactCatalogTextureToProperty(src, dst, "_MaskTex", "Mask", "Smask", "Rmask");
        TryApplyExactCatalogTextureToProperty(src, dst, "_BlendTex", "bs_b", "bss", "bsa", "bsb", "BS_b", "BSa", "BSb");
        TryApplyExactCatalogTextureToProperty(src, dst, "_ShadeTex", "shade", "Shade", "bss", "bs_b");
        TryApplyExactCatalogTextureToProperty(src, dst, "_SpecularMap", "SPmap", "Smask", "Rmask");
        TryApplyExactCatalogTextureToProperty(src, dst, "_RimEffectTex", "Rmask");
        TryApplyExactCatalogTextureToProperty(src, dst, "_EmissionMap", "Emask");
    }

    private void TryApplyExactCatalogTextureToProperty(Material src, Material dst, string property, params string[] suffixes)
    {
        if (src == null || dst == null || string.IsNullOrEmpty(property) || !dst.HasProperty(property))
            return;

        var current = dst.GetTexture(property);
        if (current != null && !IsPlaceholderTexture(current))
            return;

        foreach (var textureName in BuildExactEffectTextureNames(src.name, suffixes))
        {
            var tex = LoadCatalogTexture(textureName);
            if (tex == null)
                continue;

            TrySetTexture(dst, property, tex);
            if (dst.GetTexture(property) == tex)
            {
                if (EnableCatalogTextureLogs)
                    Debug.Log($"[CharLoader]   Catalog effect texture: '{textureName}' -> {property} for '{src.name}'");
                return;
            }
        }
    }

    private void TryApplyMaterialDependencyTextures(Material src, Material dst)
    {
        if (src == null || dst == null || BundleManager.Instance == null)
            return;

        var materialName = CleanMaterialName(src.name);
        var materialHash = FindCatalogAssetHash("Material", materialName);
        if (string.IsNullOrEmpty(materialHash))
            return;

        if (!BundleManager.Instance.TryGetDependencies(materialHash, out var deps) || deps == null || deps.Count == 0)
            return;

        var candidates = new List<CatalogTextureCandidate>();
        foreach (var entry in FindCatalogAssetsForHashes(deps))
        {
            if (!entry.Type.Equals("Texture2D", System.StringComparison.OrdinalIgnoreCase))
                continue;

            var tex = LoadCatalogTexture(entry.Name, entry.Hash);
            if (tex == null)
                continue;

            candidates.Add(new CatalogTextureCandidate(entry.Name, entry.Hash, tex));
        }

        if (candidates.Count == 0)
            return;

        var materialKey = NormalizeTextureKey(materialName);
        var useMaterialColorBase = ShouldUseGameMaterialColorBase(src);
        var applied = 0;
        foreach (var prop in dst.GetTexturePropertyNames())
        {
            if (useMaterialColorBase && (prop == "_MainTex" || prop == "_BaseMap"))
                continue;

            var current = dst.GetTexture(prop);
            if (current != null && !IsPlaceholderTexture(current))
                continue;

            if (!TryPickDependencyTexture(materialKey, prop, candidates, out var picked))
                continue;

            TrySetTexture(dst, prop, picked.Texture);
            if (dst.GetTexture(prop) == picked.Texture)
            {
                applied++;
                if ((prop == "_MainTex" || prop == "_BaseMap") && dst.HasProperty("_BaseMap") && dst.GetTexture("_BaseMap") == null)
                    TrySetTexture(dst, "_BaseMap", picked.Texture);
                if ((prop == "_MainTex" || prop == "_BaseMap") && dst.HasProperty("_MainTex") && dst.GetTexture("_MainTex") == null)
                    TrySetTexture(dst, "_MainTex", picked.Texture);

                if (EnableCatalogTextureLogs)
                    Debug.Log($"[CharLoader]   Material dependency texture: '{picked.Name}' ({picked.Hash}) -> {prop} for '{src.name}'");
            }
        }

        if (applied > 0 && IsBodySkinMaterial(materialName))
            ApplyNativeSkinTextureColors(dst);
    }

    private bool MaterialDependenciesContainSkinColorTexture(string materialName)
    {
        if (string.IsNullOrEmpty(materialName) || BundleManager.Instance == null)
            return false;

        var materialHash = FindCatalogAssetHash("Material", CleanMaterialName(materialName));
        if (string.IsNullOrEmpty(materialHash))
            return false;

        if (!BundleManager.Instance.TryGetDependencies(materialHash, out var deps) || deps == null || deps.Count == 0)
            return false;

        foreach (var entry in FindCatalogAssetsForHashes(deps))
        {
            if (!entry.Type.Equals("Texture2D", System.StringComparison.OrdinalIgnoreCase))
                continue;

            var key = NormalizeTextureKey(entry.Name);
            var isSkin = key.Contains("bodyskin") || key.Contains("skin");
            var isColor = key.Contains("col") || key.Contains("color");
            var isMask = key.Contains("mask") || key.Contains("rmask") || key.Contains("smask") ||
                         key.Contains("rim") || key.Contains("shade") || key.Contains("shadow");
            if (isSkin && isColor && !isMask)
                return true;
        }

        return false;
    }

    private string InferRecoveredOriginalShaderNameFromMaterialDependencies(string materialName)
    {
        if (string.IsNullOrEmpty(materialName) || BundleManager.Instance == null)
            return null;

        var materialHash = FindCatalogAssetHash("Material", CleanMaterialName(materialName));
        if (string.IsNullOrEmpty(materialHash))
            return null;

        if (!BundleManager.Instance.TryGetDependencies(materialHash, out var deps) || deps == null || deps.Count == 0)
            return null;

        foreach (var dep in deps)
        {
            if (RecoveredPrismOriginalShaders.TryGetShaderNameForSourceHash(dep, out var shaderName))
                return shaderName;
        }

        return null;
    }

    private static bool TryPickDependencyTexture(string materialKey, string dstProp, List<CatalogTextureCandidate> candidates, out CatalogTextureCandidate picked)
    {
        picked = null;
        if (candidates == null || candidates.Count == 0)
            return false;

        var propKey = NormalizeTextureKey(dstProp);
        var bestScore = int.MinValue;
        foreach (var candidate in candidates)
        {
            if (candidate.Texture == null)
                continue;

            var score = ScoreDependencyTextureCandidate(materialKey, propKey, candidate);
            if (score > bestScore)
            {
                bestScore = score;
                picked = candidate;
            }
        }

        return picked != null && bestScore > 0;
    }

    private static int ScoreDependencyTextureCandidate(string materialKey, string propKey, CatalogTextureCandidate candidate)
    {
        var texKey = NormalizeTextureKey(candidate.Name);
        if (!IsCompatibleMaterialTexture(materialKey, texKey))
            return -1000;

        var score = 0;
        var isMainProp = propKey.Contains("main") || propKey.Contains("base") ||
                         propKey.Contains("diffuse") || propKey.Contains("albedo");
        var isRimEffectProp = propKey.Contains("rimeffect") || propKey.Contains("rimmask");
        var isRimProp = propKey.Contains("rim") || propKey.Contains("fresnel");
        var isMaskProp = propKey.Contains("mask") || propKey.Contains("spec") ||
                         propKey.Contains("rough") || propKey.Contains("metal");
        var isShadeProp = propKey.Contains("shade") || propKey.Contains("shadow") ||
                          propKey.Contains("ramp") || propKey.Contains("toon");
        var isNormalProp = propKey.Contains("normal") || propKey.Contains("bump") ||
                           propKey.Contains("nrm");
        var isBlendProp = propKey.Contains("blend");
        var isEyeIrisProp = propKey.Contains("iris");
        var isEyeHighlightProp = propKey.Contains("highlight") || propKey.Contains("hilight") ||
                                 propKey.Contains("highligt");

        if (isMainProp)
        {
            if (!IsSafeMainTextureFallback(candidate.Name, candidate.Texture))
                return -1000;

            score += 80;
            if (texKey.Contains("col") || texKey.Contains("color")) score += 90;
            if (materialKey.Contains("skin") && (texKey.Contains("bodyskin") || texKey.Contains("skin"))) score += 120;
            if (materialKey.Contains("dress") && texKey.Contains("dress")) score += 70;
            if (materialKey.Contains("hair") && texKey.Contains("hair")) score += 70;
            if (materialKey.Contains("acce") && texKey.Contains("acce")) score += 70;
            if (texKey.Contains("mask") || texKey.Contains("rmask") || texKey.Contains("smask") ||
                texKey.Contains("rim") || texKey.Contains("shade") || texKey.Contains("bss") ||
                texKey.Contains("bsa") || texKey.Contains("bsb"))
                score -= 300;
        }
        else if (isRimProp)
        {
            if (isRimEffectProp)
            {
                if (texKey.Contains("rmask")) score += 170;
                if (texKey.Contains("rim")) score += 80;
                if (texKey.Contains("fo")) score -= 40;
            }
            else
            {
                if (texKey.Contains("rim")) score += 120;
                if (texKey.Contains("rmask")) score += 80;
                if (texKey.Contains("fo")) score += 60;
            }
            if (texKey.Contains("col") && !texKey.Contains("rim")) score -= 60;
        }
        else if (isMaskProp)
        {
            if (texKey.Contains("mask")) score += 100;
            if (texKey.Contains("smask")) score += 120;
            if (texKey.Contains("rmask")) score += 80;
            if (texKey.Contains("col")) score -= 80;
        }
        else if (isNormalProp)
        {
            if (texKey.Contains("normal") || texKey.Contains("nrm") || texKey.Contains("bump")) score += 140;
            if (texKey.Contains("col") || texKey.Contains("mask") || texKey.Contains("rim")) score -= 100;
        }
        else if (isBlendProp)
        {
            if (texKey.Contains("blend")) score += 120;
            if (texKey.Contains("bss") || texKey.Contains("bsa") || texKey.Contains("bsb")) score += 90;
            if (texKey.Contains("shade") || texKey.Contains("shadow")) score += 60;
            if (texKey.Contains("col")) score -= 70;
        }
        else if (isEyeIrisProp)
        {
            if (texKey.Contains("iris")) score += 150;
            if (texKey.Contains("eye")) score += 80;
            if (texKey.Contains("highlight") || texKey.Contains("hilight")) score -= 70;
        }
        else if (isEyeHighlightProp)
        {
            if (texKey.Contains("highlight") || texKey.Contains("hilight") || texKey.Contains("light")) score += 140;
            if (texKey.Contains("iris")) score -= 70;
        }
        else if (isShadeProp)
        {
            if (texKey.Contains("shade") || texKey.Contains("shadow")) score += 100;
            if (texKey.Contains("bss") || texKey.Contains("bsa") || texKey.Contains("bsb")) score += 70;
            if (texKey.Contains("col")) score -= 60;
        }
        else
        {
            return -1000;
        }

        if (candidate.Texture.width >= 64 && candidate.Texture.height >= 64) score += 10;
        if (candidate.Texture.width <= 4 || candidate.Texture.height <= 4) score -= 120;
        return score;
    }

    private static bool IsCompatibleMaterialTexture(string materialKey, string textureKey)
    {
        if (string.IsNullOrEmpty(materialKey) || string.IsNullOrEmpty(textureKey))
            return true;

        if (TryExtractDressIdentity(materialKey, out var matDressId, out var matDressCode))
        {
            if (TryExtractDressIdentity(textureKey, out var texDressId, out var texDressCode))
                return matDressId == texDressId &&
                       string.Equals(matDressCode, texDressCode, System.StringComparison.OrdinalIgnoreCase);

            // Common face/skin/body shared textures are allowed; unrelated dress
            // textures are not.
            return textureKey.Contains("bodyskin") ||
                   textureKey.Contains("face") ||
                   textureKey.Contains("eye") ||
                   textureKey.StartsWith("fo") ||
                   textureKey.Contains("rim");
        }

        return true;
    }

    private static string ExtractDressIdFromEntry(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null) return null;

        string Scan(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;

            var m = System.Text.RegularExpressions.Regex.Match(
                value,
                @"(?:m_dress_|dress_)(\d{4})",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success)
                return m.Groups[1].Value;

            m = System.Text.RegularExpressions.Regex.Match(
                value,
                @"(?:^|[_/\\])(\d{4})_[0-9]{2}[a-z]",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value : null;
        }

        var found = Scan(entry.file) ?? Scan(entry.BundleName);
        if (!string.IsNullOrEmpty(found)) return found;

        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
            {
                found = Scan(c);
                if (!string.IsNullOrEmpty(found)) return found;
            }
        }

        if (entry.assets != null)
        {
            foreach (var asset in entry.assets)
            {
                found = Scan(asset?.name);
                if (!string.IsNullOrEmpty(found)) return found;
            }
        }

        return null;
    }

    private static bool TryExtractDressIdentity(string key, out string dressId, out string code)
    {
        dressId = null;
        code = null;
        if (string.IsNullOrEmpty(key))
            return false;

        var m = System.Text.RegularExpressions.Regex.Match(
            key,
            @"(?:^|[^0-9a-z])(?:m)?(?:dress)?([0-9]{4})([0-9]{2}[a-z0-9]{4})(?:[^0-9a-z]|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            m = System.Text.RegularExpressions.Regex.Match(
                key,
                @"dress([0-9]{4})([0-9]{2}[a-z0-9]{4})",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        if (!m.Success)
        {
            m = System.Text.RegularExpressions.Regex.Match(
                key,
                @"([0-9]{4})([0-9]{2}[a-z0-9]{4})",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        if (!m.Success)
            return false;

        dressId = m.Groups[1].Value;
        code = m.Groups[2].Value.ToUpperInvariant();
        return true;
    }

    private static bool IsPlaceholderTexture(Texture texture)
    {
        if (texture == null)
            return false;

        var name = (texture.name ?? "").ToLowerInvariant();
        return texture == Texture2D.whiteTexture ||
               texture == Texture2D.blackTexture ||
               texture == Texture2D.grayTexture ||
               name == "white texture" ||
               name == "black texture" ||
               name == "gray texture" ||
               name == "grey texture" ||
               name == "white" ||
               name == "black" ||
               name == "gray" ||
               name == "grey";
    }

    private static void ApplyNativeSkinTextureColors(Material material)
    {
        if (material == null)
            return;

        if (material.HasProperty("_BaseColor"))
            material.SetColor("_BaseColor", Color.white);
        if (material.HasProperty("_Color"))
            material.SetColor("_Color", Color.white);
        if (material.HasProperty("_AmbientColor"))
            material.SetColor("_AmbientColor", new Color(1.0f, 0.92f, 0.86f, 1f));
        if (material.HasProperty("_ShadowColor"))
            material.SetColor("_ShadowColor", PreviewSkinShadowColor);
        if (material.HasProperty("_DarkColor"))
            material.SetColor("_DarkColor", PreviewSkinDarkColor);
    }

    private static bool HasUsableBaseTexture(Material material)
    {
        if (material == null)
            return false;

        Texture tex = null;
        if (material.HasProperty("_MainTex"))
            tex = material.GetTexture("_MainTex");
        if (tex == null && material.HasProperty("_BaseMap"))
            tex = material.GetTexture("_BaseMap");

        return tex != null && !IsPlaceholderTexture(tex);
    }

    private static List<string> BuildExactMainTextureNames(string materialName)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(materialName))
            return result;

        var seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        void Add(string name)
        {
            if (!string.IsNullOrEmpty(name) && seen.Add(name))
                result.Add(name);
        }

        var clean = CleanMaterialName(materialName);
        var parts = clean.Split('_');

        // M_0480_01PDSD_dress_00 -> Dress_0480_01PDSD_00_col
        if (parts.Length == 5 &&
            parts[0].Equals("M", System.StringComparison.OrdinalIgnoreCase) &&
            parts[3].Equals("dress", System.StringComparison.OrdinalIgnoreCase))
        {
            AddDressColorCandidates(parts[1], parts[2], parts[4], null, Add);
        }

        // M_2164_18ANAK_dress_00_01 -> Dress_2164_18ANAK_00_col_01
        if (parts.Length >= 6 &&
            parts[0].Equals("M", System.StringComparison.OrdinalIgnoreCase) &&
            parts[3].Equals("dress", System.StringComparison.OrdinalIgnoreCase))
        {
            AddDressColorCandidates(parts[1], parts[2], parts[4], parts[5], Add);
        }

        // M_Dress_2219_18IMCF_00 / m_dress_2219_18imcf_00.prefab source names
        // -> Dress_2219_18IMCF_00_col_01 / _02.
        if (parts.Length >= 5 &&
            parts[0].Equals("M", System.StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("Dress", System.StringComparison.OrdinalIgnoreCase))
        {
            var variant = parts.Length >= 6 ? parts[5] : null;
            AddDressColorCandidates(parts[2], parts[3], parts[4], variant, Add);
        }

        // m_dress_2219_18imcf_00 / m_dress_2219_18imcf_00_01
        // occasionally appears after path/file-name based lookup.
        if (parts.Length >= 4 &&
            parts[0].Equals("m", System.StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("dress", System.StringComparison.OrdinalIgnoreCase))
        {
            var slot = parts.Length >= 5 ? parts[4] : "00";
            var variant = parts.Length >= 6 ? parts[5] : null;
            AddDressColorCandidates(parts[2], parts[3], slot, variant, Add);
        }

        // Some skin materials in the player do not use a color texture, but the
        // catalog may still contain one for special costumes. Try it before
        // falling back to the tuned skin color.
        if (parts.Length == 5 &&
            parts[0].Equals("M", System.StringComparison.OrdinalIgnoreCase) &&
            parts[3].Equals("skin", System.StringComparison.OrdinalIgnoreCase))
        {
            var characterPrefix = parts[2].Length >= 2 ? parts[2].Substring(0, 2) : "";
            Add($"{characterPrefix}_bodyskin_{parts[1]}_col");
            Add($"Skin_{parts[1]}_{parts[2]}_{parts[4]}_col");
            Add($"Body_{parts[1]}_{parts[2]}_{parts[4]}_col");
            Add($"Dress_{parts[1]}_{parts[2]}_{parts[4]}_skin_col");
        }

        // M_Acce_22164_18ANAK_18 -> Acce_22164_18ANAK_18_col
        // M_Acce_02480_05ANES_05_01 -> Acce_02480_05ANES_05_col_01
        if (parts.Length >= 5 &&
            parts[0].Equals("M", System.StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("Acce", System.StringComparison.OrdinalIgnoreCase))
        {
            var textureName = $"Acce_{parts[2]}_{parts[3]}_{parts[4]}_col";
            if (parts.Length >= 6 && !parts[5].Equals("zbias", System.StringComparison.OrdinalIgnoreCase))
                textureName += "_" + parts[5];
            Add(textureName);
        }

        return result;
    }

    private static void AddDressColorCandidates(string dressId, string code, string slot, string variant, System.Action<string> add)
    {
        if (string.IsNullOrEmpty(dressId) || string.IsNullOrEmpty(code) || string.IsNullOrEmpty(slot) || add == null)
            return;

        var normalizedCode = code.ToUpperInvariant();
        void AddCaseVariants(string suffix)
        {
            add($"Dress_{dressId}_{normalizedCode}_{slot}_col{suffix}");
            add($"Dress_{dressId}_{code}_{slot}_col{suffix}");
            add($"dress_{dressId}_{code.ToLowerInvariant()}_{slot}_col{suffix}");
        }

        if (!string.IsNullOrEmpty(variant) && !variant.Equals("zbias", System.StringComparison.OrdinalIgnoreCase))
        {
            AddCaseVariants("_" + variant);
            return;
        }

        AddCaseVariants("");
        AddCaseVariants("_01");
        AddCaseVariants("_02");
        AddCaseVariants("_03");
    }

    private static List<string> BuildExactEffectTextureNames(string materialName, params string[] suffixes)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(materialName) || suffixes == null || suffixes.Length == 0)
            return result;

        var seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        void Add(string name)
        {
            if (!string.IsNullOrEmpty(name) && seen.Add(name))
                result.Add(name);
        }

        var clean = materialName.Replace("(Instance)", "").Replace("(instance)", "").Trim();
        var parts = clean.Split('_');

        // M_0480_01PDSD_dress_00 -> Dress_0480_01PDSD_00_Smask/Rmask/Emask
        // M_2164_18ANAK_dress_00_01 -> Dress_2164_18ANAK_00_Smask_01
        if (parts.Length >= 5 &&
            parts[0].Equals("M", System.StringComparison.OrdinalIgnoreCase) &&
            parts[3].Equals("dress", System.StringComparison.OrdinalIgnoreCase))
        {
            var baseName = $"Dress_{parts[1]}_{parts[2]}_{parts[4]}";
            var noSlotBaseName = $"Dress_{parts[1]}_{parts[2]}";
            var variant = parts.Length >= 6 && !string.IsNullOrEmpty(parts[5]) ? parts[5] : null;
            foreach (var suffix in suffixes)
            {
                Add($"{baseName}_{suffix}");
                Add($"{baseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}");
                Add($"{baseName}_col_{suffix}");
                Add($"{noSlotBaseName}_{suffix}");
                Add($"{noSlotBaseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}");
                if (!string.IsNullOrEmpty(variant))
                {
                    Add($"{baseName}_{suffix}_{variant}");
                    Add($"{baseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}_{variant}");
                    Add($"{baseName}_col_{suffix}_{variant}");
                    Add($"{noSlotBaseName}_{suffix}_{variant}");
                    Add($"{noSlotBaseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}_{variant}");
                }
            }
        }

        // M_Dress_2219_18IMCF_00 / m_dress_2219_18imcf_00.
        if (parts.Length >= 5 &&
            parts[0].Equals("M", System.StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("Dress", System.StringComparison.OrdinalIgnoreCase))
        {
            var baseName = $"Dress_{parts[2]}_{parts[3]}_{parts[4]}";
            var noSlotBaseName = $"Dress_{parts[2]}_{parts[3]}";
            var variant = parts.Length >= 6 && !string.IsNullOrEmpty(parts[5]) ? parts[5] : null;
            foreach (var suffix in suffixes)
            {
                Add($"{baseName}_{suffix}");
                Add($"{baseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}");
                Add($"{baseName}_col_{suffix}");
                Add($"{noSlotBaseName}_{suffix}");
                Add($"{noSlotBaseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}");
                if (!string.IsNullOrEmpty(variant))
                {
                    Add($"{baseName}_{suffix}_{variant}");
                    Add($"{baseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}_{variant}");
                    Add($"{noSlotBaseName}_{suffix}_{variant}");
                    Add($"{noSlotBaseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}_{variant}");
                }
            }
        }

        // M_Acce_22164_18ANAK_18 -> Acce_22164_18ANAK_18_Rmask
        // M_Acce_02480_05ANES_05_01 -> Acce_02480_05ANES_05_Rmask_01
        if (parts.Length >= 5 &&
            parts[0].Equals("M", System.StringComparison.OrdinalIgnoreCase) &&
            parts[1].Equals("Acce", System.StringComparison.OrdinalIgnoreCase))
        {
            var baseName = $"Acce_{parts[2]}_{parts[3]}_{parts[4]}";
            var variant = parts.Length >= 6 && !parts[5].Equals("zbias", System.StringComparison.OrdinalIgnoreCase)
                ? parts[5]
                : null;
            foreach (var suffix in suffixes)
            {
                Add($"{baseName}_{suffix}");
                Add($"{baseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}");
                if (!string.IsNullOrEmpty(variant))
                {
                    Add($"{baseName}_{suffix}_{variant}");
                    Add($"{baseName.ToLowerInvariant()}_{suffix.ToLowerInvariant()}_{variant}");
                }
            }
        }

        return result;
    }

    private Texture LoadCatalogTexture(string textureName)
    {
        if (string.IsNullOrEmpty(textureName))
            return null;

        var hash = FindCatalogAssetHash("Texture2D", textureName);
        if (string.IsNullOrEmpty(hash))
        {
            _catalogTextureCache[textureName] = null;
            return null;
        }

        return LoadCatalogTexture(textureName, hash);
    }

    private Texture LoadCatalogTexture(string textureName, string hash)
    {
        if (string.IsNullOrEmpty(textureName) || string.IsNullOrEmpty(hash))
            return null;

        var cacheKey = hash + "\t" + textureName;
        if (_catalogTextureCache.TryGetValue(cacheKey, out var cachedByHash))
            return cachedByHash;
        if (_catalogTextureCache.TryGetValue(textureName, out var cachedByName) && cachedByName != null)
            return cachedByName;

        var bundle = BundleManager.Instance != null ? BundleManager.Instance.LoadWithDeps(hash) : null;
        if (bundle == null)
        {
            if (EnableCatalogTextureLogs)
                Debug.LogWarning($"[CharLoader]   Catalog texture bundle not found for '{textureName}': {hash}");
            _catalogTextureCache[cacheKey] = null;
            return null;
        }

        var tex = bundle.LoadAsset<Texture2D>(textureName);
        if (tex == null)
            tex = LoadTextureByCatalogAssetPath(bundle, textureName, hash);
        if (tex == null)
            tex = LoadTextureByBundlePath(bundle, textureName);
        if (tex == null)
        {
            if (EnableCatalogTextureLogs)
                Debug.LogWarning($"[CharLoader]   Catalog texture asset not found in bundle '{hash}': {textureName}");
            _catalogTextureCache[cacheKey] = null;
            return null;
        }

        _catalogTextureCache[cacheKey] = tex;
        _catalogTextureCache[textureName] = tex;
        return tex;
    }

    private Texture2D LoadTextureByCatalogAssetPath(AssetBundle bundle, string textureName, string hash)
    {
        if (bundle == null || string.IsNullOrEmpty(hash))
            return null;

        var wanted = NormalizeTextureAssetName(textureName);
        foreach (var entry in FindCatalogAssetsByHash(hash))
        {
            if (!entry.Type.Equals("AssetBundle", System.StringComparison.OrdinalIgnoreCase))
                continue;

            var assetPath = entry.Name;
            if (string.IsNullOrEmpty(assetPath))
                continue;

            var fileName = Path.GetFileNameWithoutExtension(assetPath);
            if (!string.Equals(NormalizeTextureAssetName(fileName), wanted, System.StringComparison.OrdinalIgnoreCase))
                continue;

            var tex = bundle.LoadAsset<Texture2D>(assetPath);
            if (tex != null)
                return tex;

            tex = bundle.LoadAsset<Texture2D>(assetPath.ToLowerInvariant());
            if (tex != null)
                return tex;
        }

        return null;
    }

    private static Texture2D LoadTextureByBundlePath(AssetBundle bundle, string textureName)
    {
        if (bundle == null || string.IsNullOrEmpty(textureName))
            return null;

        var wanted = NormalizeTextureAssetName(textureName);
        foreach (var assetPath in bundle.GetAllAssetNames())
        {
            if (string.IsNullOrEmpty(assetPath))
                continue;

            var fileName = Path.GetFileNameWithoutExtension(assetPath);
            if (!string.Equals(NormalizeTextureAssetName(fileName), wanted, System.StringComparison.OrdinalIgnoreCase))
                continue;

            var tex = bundle.LoadAsset<Texture2D>(assetPath);
            if (tex != null)
                return tex;
        }

        var allTextures = bundle.LoadAllAssets<Texture2D>();
        foreach (var tex in allTextures)
        {
            if (tex != null && string.Equals(NormalizeTextureAssetName(tex.name), wanted, System.StringComparison.OrdinalIgnoreCase))
                return tex;
        }

        return null;
    }

    private static string NormalizeTextureAssetName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return "";

        return Path.GetFileNameWithoutExtension(name).Replace("_", "").Replace("-", "").ToLowerInvariant();
    }

    private Material LoadCatalogMaterial(string materialName)
    {
        materialName = CleanMaterialName(materialName);
        if (string.IsNullOrEmpty(materialName))
            return null;

        if (_catalogMaterialCache.TryGetValue(materialName, out var cached))
            return cached;

        _catalogMaterialCache[materialName] = null;
        var hash = FindCatalogAssetHash("Material", materialName);
        if (string.IsNullOrEmpty(hash) || BundleManager.Instance == null)
            return null;

        var bundle = BundleManager.Instance.LoadWithDeps(hash);
        if (bundle == null)
        {
            Debug.LogWarning($"[CharLoader]   Catalog material bundle not found for '{materialName}': {hash}");
            return null;
        }

        Material material = null;
        try
        {
            material = bundle.LoadAsset<Material>(materialName);
        }
        catch
        {
            material = null;
        }

        if (material == null)
        {
            try
            {
                foreach (var candidate in bundle.LoadAllAssets<Material>())
                {
                    if (candidate == null)
                        continue;

                    if (CleanMaterialName(candidate.name).Equals(materialName, System.StringComparison.OrdinalIgnoreCase))
                    {
                        material = candidate;
                        break;
                    }
                }
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[CharLoader]   Failed to scan catalog material bundle '{hash}' for '{materialName}': {ex.Message}");
            }
        }

        if (material == null)
        {
            Debug.LogWarning($"[CharLoader]   Catalog material asset not found in bundle '{hash}': {materialName}");
            return null;
        }

        _catalogMaterialCache[materialName] = material;
        return material;
    }

    private List<CatalogAssetEntry> FindCatalogAssetsByHash(string hash)
    {
        if (string.IsNullOrEmpty(hash))
            return new List<CatalogAssetEntry>();

        return FindCatalogAssetsForHashes(new[] { hash });
    }

    private List<CatalogAssetEntry> FindCatalogAssetsForHashes(IEnumerable<string> hashes)
    {
        var result = new List<CatalogAssetEntry>();
        if (hashes == null)
            return result;

        var missing = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        foreach (var hash in hashes)
        {
            if (string.IsNullOrEmpty(hash))
                continue;

            if (_catalogAssetsByHashCache.TryGetValue(hash, out var cached))
            {
                result.AddRange(cached);
                continue;
            }

            _catalogAssetsByHashCache[hash] = new List<CatalogAssetEntry>();
            missing.Add(hash);
        }

        if (missing.Count == 0)
            return result;

        if (!File.Exists(AssetCatalogPath))
            return result;

        try
        {
            foreach (var line in File.ReadLines(AssetCatalogPath))
            {
                var cols = line.Split('\t');
                if (cols.Length < 3 || !missing.Contains(cols[2]))
                    continue;

                var entry = new CatalogAssetEntry(cols[0], cols[1], cols[2]);
                _catalogAssetsByHashCache[cols[2]].Add(entry);
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[CharLoader] Failed to scan asset catalog for material dependency hashes: {ex.Message}");
        }

        foreach (var hash in hashes)
        {
            if (!string.IsNullOrEmpty(hash) && _catalogAssetsByHashCache.TryGetValue(hash, out var cached))
                result.AddRange(cached);
        }

        return result;
    }

    private string FindCatalogAssetHash(string assetType, string assetName)
    {
        assetName = CleanMaterialName(assetName);
        var cacheKey = assetType + "\t" + assetName;
        if (_catalogAssetHashCache.TryGetValue(cacheKey, out var cached))
            return cached;

        _catalogAssetHashCache[cacheKey] = null;

        if (assetType == "Texture2D" && TryFindFastColorTextureHash(assetName, out var dressHash))
        {
            _catalogAssetHashCache[cacheKey] = dressHash;
            return dressHash;
        }

        if (assetType == "Texture2D")
        {
            EnsureTextureAssetIndex();
            if (_catalogAssetHashCache.TryGetValue(cacheKey, out var textureHash) && !string.IsNullOrEmpty(textureHash))
                return textureHash;
            // This index covers every Texture2D row. A miss after a successful
            // full scan is definitive; rescanning the 160 MB catalog for each
            // optional effect-map name stalls character loading for seconds.
            if (_textureAssetIndexComplete)
                return null;
        }

        if (assetType == "Material")
        {
            EnsureMaterialAssetIndex();
            if (_catalogAssetHashCache.TryGetValue(cacheKey, out var materialHash) && !string.IsNullOrEmpty(materialHash))
                return materialHash;
            if (_materialAssetIndexComplete)
                return null;
        }

        if (!File.Exists(AssetCatalogPath))
        {
            Debug.LogWarning($"[CharLoader] Asset catalog not found: {AssetCatalogPath}");
            return null;
        }

        var prefix = assetType + "\t" + assetName + "\t";
        try
        {
            foreach (var line in File.ReadLines(AssetCatalogPath))
            {
                if (!line.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
                    continue;

                var cols = line.Split('\t');
                if (cols.Length >= 3)
                {
                    _catalogAssetHashCache[cacheKey] = cols[2];
                    return cols[2];
                }
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[CharLoader] Failed to scan asset catalog for '{assetName}': {ex.Message}");
        }

        return null;
    }

    private void EnsureMaterialAssetIndex()
    {
        if (_materialAssetIndexLoaded)
            return;

        _materialAssetIndexLoaded = true;
        if (!File.Exists(AssetCatalogPath))
        {
            Debug.LogWarning($"[CharLoader] Asset catalog not found: {AssetCatalogPath}");
            return;
        }

        int loaded = 0;
        try
        {
            foreach (var line in File.ReadLines(AssetCatalogPath))
            {
                if (!line.StartsWith("Material\t", System.StringComparison.OrdinalIgnoreCase))
                    continue;

                var cols = line.Split('\t');
                if (cols.Length < 3)
                    continue;

                var name = CleanMaterialName(cols[1]);
                if (string.IsNullOrEmpty(name))
                    continue;

                var key = "Material\t" + name;
                if (!_catalogAssetHashCache.TryGetValue(key, out var existing) || string.IsNullOrEmpty(existing))
                {
                    _catalogAssetHashCache[key] = cols[2];
                    loaded++;
                }
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[CharLoader] Failed to load material catalog index: {ex.Message}");
            return;
        }

        _materialAssetIndexComplete = true;
        if (EnableCatalogTextureLogs)
            Debug.Log($"[CharLoader] material catalog index loaded: {loaded} entries");
    }

    private void EnsureTextureAssetIndex()
    {
        if (_textureAssetIndexLoaded)
            return;

        _textureAssetIndexLoaded = true;
        if (!File.Exists(AssetCatalogPath))
        {
            Debug.LogWarning($"[CharLoader] Asset catalog not found: {AssetCatalogPath}");
            return;
        }

        int textures = 0;
        int bundlePaths = 0;
        try
        {
            foreach (var line in File.ReadLines(AssetCatalogPath))
            {
                if (!line.StartsWith("Texture2D\t", System.StringComparison.OrdinalIgnoreCase) &&
                    !line.StartsWith("AssetBundle\t", System.StringComparison.OrdinalIgnoreCase))
                    continue;
                var cols = line.Split('\t');
                if (cols.Length < 3)
                    continue;

                if (cols[0].Equals("Texture2D", System.StringComparison.OrdinalIgnoreCase))
                {
                    var name = CleanMaterialName(cols[1]);
                    if (string.IsNullOrEmpty(name))
                        continue;

                    var key = "Texture2D\t" + name;
                    if (!_catalogAssetHashCache.TryGetValue(key, out var existing) || string.IsNullOrEmpty(existing))
                    {
                        _catalogAssetHashCache[key] = cols[2];
                        textures++;
                    }
                }
                else if (cols[0].Equals("AssetBundle", System.StringComparison.OrdinalIgnoreCase))
                {
                    if (!_catalogAssetsByHashCache.TryGetValue(cols[2], out var entries))
                    {
                        entries = new List<CatalogAssetEntry>();
                        _catalogAssetsByHashCache[cols[2]] = entries;
                    }

                    entries.Add(new CatalogAssetEntry(cols[0], cols[1], cols[2]));
                    bundlePaths++;
                }
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[CharLoader] Failed to load texture catalog index: {ex.Message}");
            return;
        }

        _textureAssetIndexComplete = true;
        if (EnableCatalogTextureLogs)
            Debug.Log($"[CharLoader] texture catalog index loaded: textures={textures}, bundlePaths={bundlePaths}");
    }

    // Parse the large catalog while Unity continues rendering the loading UI.
    // The worker owns its dictionaries; Unity objects and loader caches are only
    // touched on the main thread after the task completes.
    private void BeginTextureCatalogWarmup()
    {
        if ((_textureAssetIndexLoaded && _materialAssetIndexLoaded) || _textureCatalogWarmup != null)
            return;
        var path = AssetCatalogPath;
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;
        _textureCatalogWarmup = System.Threading.Tasks.Task.Run(() => ReadTextureCatalogWithCache(path));
    }

    private IEnumerator FinishTextureCatalogWarmup()
    {
        var task = _textureCatalogWarmup;
        if (task == null) yield break;
        while (!task.IsCompleted) yield return null;
        // A separate synchronous caller may already have built either index.
        if (!_textureAssetIndexLoaded || !_materialAssetIndexLoaded)
        {
            if (task.Status == System.Threading.Tasks.TaskStatus.RanToCompletion)
            {
                var perf = StartPerf();
                var snapshot = task.Result;
                PublishTextureCatalogSnapshot(snapshot);
                LogPerf("Prefetch/CommitTextureCatalog", perf);
                Debug.Log($"[CharLoader] asset catalog ready in background: textures={snapshot.TextureHashes.Count}, materials={snapshot.MaterialHashes.Count}, bundleHashes={snapshot.BundlePaths.Count}, source={snapshot.Source}, readMs={snapshot.ReadMilliseconds:F1}");
            }
            else
                Debug.LogWarning("[CharLoader] Texture catalog background scan failed; synchronous fallback remains available: " + task.Exception);
        }
        if (_textureCatalogWarmup == task) _textureCatalogWarmup = null;
    }

    private bool TryFindFastColorTextureHash(string assetName, out string hash)
    {
        hash = null;
        if (string.IsNullOrEmpty(assetName))
        {
            return false;
        }

        if (assetName.StartsWith("Dress_", System.StringComparison.OrdinalIgnoreCase) &&
            assetName.IndexOf("_col", System.StringComparison.OrdinalIgnoreCase) >= 0)
            EnsureColorTextureIndex(DressColorTextureIndexPath, ref _dressColorTextureIndexLoaded, "dress");

        if (assetName.StartsWith("Acce_", System.StringComparison.OrdinalIgnoreCase) &&
            assetName.IndexOf("_col", System.StringComparison.OrdinalIgnoreCase) >= 0)
            EnsureColorTextureIndex(AccessoryColorTextureIndexPath, ref _accessoryColorTextureIndexLoaded, "accessory");

        return _catalogAssetHashCache.TryGetValue("Texture2D\t" + assetName, out hash) && !string.IsNullOrEmpty(hash);
    }

    private void EnsureColorTextureIndex(string path, ref bool loadedFlag, string label)
    {
        if (loadedFlag)
            return;

        loadedFlag = true;

        if (!File.Exists(path))
        {
            Debug.LogWarning($"[CharLoader] {label} color texture index not found: {path}");
            return;
        }

        int loaded = 0;
        try
        {
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrEmpty(line))
                    continue;

                var cols = line.Split('\t');
                if (cols.Length < 3 || cols[0] != "Texture2D")
                    continue;

                _catalogAssetHashCache["Texture2D\t" + cols[1]] = cols[2];
                loaded++;
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[CharLoader] Failed to load {label} color texture index: {ex.Message}");
            return;
        }

        if (EnableCatalogTextureLogs)
            Debug.Log($"[CharLoader] {label} color texture index loaded: {loaded} entries");
    }

    private static int ScoreMainTextureCandidate(string materialKey, string propName, Texture tex)
    {
        var propKey = NormalizeTextureKey(propName);
        var texKey = NormalizeTextureKey(tex != null ? tex.name : "");
        int score = 0;

        if (propKey.Contains("main")) score += 80;
        if (propKey.Contains("base")) score += 60;
        if (propKey.Contains("albedo")) score += 60;
        if (propKey.Contains("diffuse")) score += 60;
        if (propKey.Contains("color")) score += 45;
        if (propKey.Contains("col")) score += 45;
        if (propKey.Contains("tex") || propKey.Contains("texture")) score += 10;

        if (!string.IsNullOrEmpty(materialKey) && !string.IsNullOrEmpty(texKey))
        {
            if (texKey.Contains("col")) score += 55;
            if (materialKey.Contains("dress") && texKey.Contains("dress")) score += 35;
            if (materialKey.Contains("hair") && texKey.Contains("hair")) score += 35;
            if (materialKey.Contains("skin") && (texKey.Contains("skin") || texKey.Contains("body"))) score += 35;

            if (texKey == materialKey) score += 80;
            else if (texKey.Contains(materialKey) || materialKey.Contains(texKey)) score += 45;
        }

        if (tex != null)
        {
            if (tex.width >= 128 && tex.height >= 128) score += 20;
            if (tex.width <= 16 || tex.height <= 16) score -= 80;
        }

        return score;
    }

    private static bool IsSafeMainTextureFallback(string propName, Texture tex)
    {
        if (!(tex is Texture2D)) return false;
        if (tex.dimension == TextureDimension.Cube) return false;

        var propKey = NormalizeTextureKey(propName);
        var texKey = NormalizeTextureKey(tex.name);
        var combined = propKey + " " + texKey;

        if (string.IsNullOrEmpty(texKey)) return false;
        if (texKey == "white" || texKey == "black" || texKey == "gray" || texKey == "grey") return false;
        if (tex.width <= 4 || tex.height <= 4) return false;

        string[] blocked =
        {
            "normal", "bump", "nrm", "mask", "masked", "shade", "shadow", "ramp",
            "spec", "metal", "smooth", "rough", "rim", "outline", "noise",
            "ao", "alpha", "matcap", "lut", "hole", "emiss", "emission"
        };

        foreach (var word in blocked)
        {
            if (combined.Contains(word))
                return false;
        }

        return true;
    }

    private static string NormalizeTextureKey(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";

        value = value.ToLowerInvariant();
        value = value.Replace("(instance)", "");
        value = value.Replace("mat_", "");
        value = value.Replace("material_", "");
        if (value.StartsWith("m_")) value = value.Substring(2);
        if (value.StartsWith("t_")) value = value.Substring(2);

        var chars = new char[value.Length];
        int count = 0;
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                chars[count++] = c;
        }
        return new string(chars, 0, count);
    }

    private static string CleanMaterialName(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        return value
            .Replace("(Instance)", "")
            .Replace("(instance)", "")
            .Replace("(Clone)", "")
            .Replace("(clone)", "")
            .Replace("_ScenePreview", "")
            .Replace("_scenepreview", "")
            .Replace("_PreviewMovie", "")
            .Replace("_previewmovie", "")
            .Replace("_ViewerForced", "")
            .Replace("_viewerforced", "")
            .Replace("_Preview", "")
            .Replace("_preview", "")
            .Trim();
    }

    private bool TrySetRemappedTexture(Material dst, string dstProp, string srcProp, Texture tex)
    {
        if ((dstProp == "_MainTex" || dstProp == "_BaseMap") && !IsSafeMainTextureFallback(srcProp, tex))
            return false;

        TrySetTexture(dst, dstProp, tex);
        return dst.GetTexture(dstProp) == tex;
    }
    private void TrySetTexture(Material dst, string prop, Texture tex)
    {
        if (!dst.HasProperty(prop)) return;

        bool dstIsCube = prop.Equals("_AngelRingTex", System.StringComparison.OrdinalIgnoreCase);
        bool texIsCube = tex is Cubemap || (tex is RenderTexture rt && rt.dimension == TextureDimension.Cube);

        if (dstIsCube && !texIsCube) return;
        if (!dstIsCube && texIsCube) return;

        // Eye mesh UVs intentionally spill past 0-1; clamp so edge padding
        // does not tile a second iris into the sclera.
        if (tex is Texture2D eyeTex2D &&
            (prop.Equals("_IrisTex", System.StringComparison.OrdinalIgnoreCase) ||
             prop.Equals("_HighLightTex", System.StringComparison.OrdinalIgnoreCase) ||
             prop.Equals("_BaseTex", System.StringComparison.OrdinalIgnoreCase) ||
             prop.Equals("_ParallaxMap", System.StringComparison.OrdinalIgnoreCase)))
        {
            eyeTex2D.wrapMode = TextureWrapMode.Clamp;
        }

        dst.SetTexture(prop, tex);
    }

    private static readonly Dictionary<string, string[]> ColorAliasMap = new()
    {
        ["_BaseColor"]  = new[] { "_Color", "_BaseColor", "_MainColor", "_Tint", "_TintColor", "_DiffuseColor", "_Base_Color", "_Main_Color", "_Color0", "_Color1", "_Color2", "_1st_Color", "_2nd_Color" },
        ["_ShadowColor"]= new[] { "_ShadowColor", "_ShadeColor", "_DarkColor" },
        ["_DarkColor"]  = new[] { "_DarkColor", "_ShadowColor", "_ShadeColor" },
        ["_BrightColor"]= new[] { "_BrightColor", "_LightColor" },
        ["_AmbientColor"]= new[] { "_AmbientColor", "_PersonalLight" },
        ["_PersonalLight"]= new[] { "_PersonalLight" },
        ["_EmissionColor"] = new[] { "_EmissionColor", "_EmitColor" },
        ["_SpecularColor"] = new[] { "_SpecularColor", "_SpecColor" },
        ["_RimColor"]   = new[] { "_RimColor", "_FresnelColor" },
        ["_OutlineColor"]= new[] { "_OutlineColor" },
    };

    private void RemapColors(Dictionary<string, Color> saved, Material dst)
    {
        foreach (var pair in ColorAliasMap)
        {
            if (!dst.HasProperty(pair.Key)) continue;

            foreach (var alias in pair.Value)
            {
                if (saved.TryGetValue(alias, out var c))
                {
                    dst.SetColor(pair.Key, c);
                    break;
                }
            }
        }
    }

    private void ApplyNoMainTextureFallbacks(Material src, Dictionary<string, Texture> savedTex, Dictionary<string, Color> savedColors, Material dst)
    {
        if (dst == null || !dst.HasProperty("_MainTex"))
            return;

        var current = dst.GetTexture("_MainTex");
        if (current != null && !IsPlaceholderTexture(current))
            return;

        // Some original CharacterOutline costume materials intentionally have no
        // _MainTex. The game shader derives the body color from _DarkColor /
        // _BrightColor plus masks/spec/rim. Do not also multiply _BaseColor by
        // _DarkColor here, otherwise the costume becomes too flat/dark and no
        // longer matches in-game.
        if (ShouldUseGameMaterialColorBase(src))
        {
            if (dst.HasProperty("_BaseColor"))
                dst.SetColor("_BaseColor", Color.white);
            if (dst.HasProperty("_Color"))
                dst.SetColor("_Color", Color.white);
            return;
        }

        if (dst.HasProperty("_BaseColor") && TryPickFallbackBaseColor(savedColors, out var colorProp, out var color))
        {
            dst.SetColor("_BaseColor", color);
            if (EnableCatalogTextureLogs)
                Debug.Log($"[CharLoader]   No _MainTex, using color '{colorProp}'={ColorToLog(color)} for '{src.name}'");
            return;
        }

        if (EnableCatalogTextureLogs)
            Debug.LogWarning($"[CharLoader]   No _MainTex/color fallback for '{src.name}'. Textures: {TexturePropsToLog(savedTex)} Colors: {ColorPropsToLog(savedColors)}");
    }

    private static bool TryPickFallbackBaseColor(Dictionary<string, Color> colors, out string propName, out Color color)
    {
        propName = null;
        color = Color.white;
        int bestScore = int.MinValue;

        foreach (var kv in colors)
        {
            var key = NormalizeTextureKey(kv.Key);
            if (key.Contains("outline") || key.Contains("shadow") || key.Contains("shade") ||
                key.Contains("rim") || key.Contains("spec") || key.Contains("emission") ||
                key.Contains("emit"))
                continue;

            var c = kv.Value;
            if (c.a <= 0.001f) continue;

            int score = 0;
            if (key.Contains("base")) score += 60;
            if (key.Contains("main")) score += 60;
            if (key.Contains("diffuse")) score += 55;
            if (key.Contains("color")) score += 45;
            if (key.Contains("tint")) score += 35;

            float max = Mathf.Max(c.r, Mathf.Max(c.g, c.b));
            float min = Mathf.Min(c.r, Mathf.Min(c.g, c.b));
            float saturation = max - min;
            float brightness = (c.r + c.g + c.b) / 3f;

            if (brightness > 0.95f && saturation < 0.03f) score -= 100;
            else score += 30;

            if (score > bestScore)
            {
                bestScore = score;
                propName = kv.Key;
                color = c;
            }
        }

        return propName != null && bestScore > 0;
    }

    private static string TexturePropsToLog(Dictionary<string, Texture> textures)
    {
        if (textures == null || textures.Count == 0) return "(none)";
        var parts = new List<string>();
        foreach (var kv in textures)
            parts.Add($"{kv.Key}={kv.Value.name}");
        return string.Join(", ", parts);
    }

    private static string ColorPropsToLog(Dictionary<string, Color> colors)
    {
        if (colors == null || colors.Count == 0) return "(none)";
        var parts = new List<string>();
        foreach (var kv in colors)
            parts.Add($"{kv.Key}={ColorToLog(kv.Value)}");
        return string.Join(", ", parts);
    }

    private sealed class WhiteMaterialDiagnostic
    {
        public string part;
        public string rendererName;
        public string materialName;
        public string sourceShader;
        public string destShader;
        public string textureLog;
        public string colorLog;
        public string catalogKey;
    }

    private sealed class TextureCatalogSnapshot
    {
        public readonly Dictionary<string, string> TextureHashes = new(System.StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> MaterialHashes = new(System.StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, List<CatalogAssetEntry>> BundlePaths = new(System.StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, string> CombinedHashes = new();
        public string Source = "text";
        public double ReadMilliseconds;
    }

    private sealed class CatalogAssetEntry
    {
        public readonly string Type;
        public readonly string Name;
        public readonly string Hash;

        public CatalogAssetEntry(string type, string name, string hash)
        {
            Type = type ?? "";
            Name = name ?? "";
            Hash = hash ?? "";
        }
    }

    private sealed class CatalogTextureCandidate
    {
        public readonly string Name;
        public readonly string Hash;
        public readonly Texture Texture;

        public CatalogTextureCandidate(string name, string hash, Texture texture)
        {
            Name = name ?? "";
            Hash = hash ?? "";
            Texture = texture;
        }
    }

    private sealed class MaterialTextureIndexEntry
    {
        public readonly string Property;
        public readonly string TextureName;
        public readonly string Hash;

        public MaterialTextureIndexEntry(string property, string textureName, string hash)
        {
            Property = property ?? "";
            TextureName = textureName ?? "";
            Hash = hash ?? "";
        }
    }

    private void CollectWhiteMaterialDiagnostic(string partName, Renderer renderer, Material src, Material dst, List<WhiteMaterialDiagnostic> diagnostics)
    {
        if (renderer == null || src == null || dst == null)
            return;

        if (!dst.HasProperty("_MainTex") || dst.GetTexture("_MainTex") != null)
            return;

        var textures = CollectMaterialTextures(src);
        var colors = CollectMaterialColors(src);
        diagnostics.Add(new WhiteMaterialDiagnostic
        {
            part = partName,
            rendererName = renderer.gameObject.name,
            materialName = src.name,
            sourceShader = src.shader != null ? src.shader.name : "NULL",
            destShader = dst.shader != null ? dst.shader.name : "NULL",
            textureLog = TexturePropsToLog(textures),
            colorLog = ColorPropsToLog(colors),
            catalogKey = BuildCatalogLookupKey(src.name)
        });
    }

    private Dictionary<string, Texture> CollectMaterialTextures(Material mat)
    {
        var result = new Dictionary<string, Texture>();
        if (mat == null) return result;

        foreach (var prop in mat.GetTexturePropertyNames())
        {
            var tex = mat.GetTexture(prop);
            if (tex != null)
                result[prop] = tex;
        }
        return result;
    }

    private Dictionary<string, Color> CollectMaterialColors(Material mat)
    {
        var result = new Dictionary<string, Color>();
        if (mat == null || mat.shader == null) return result;

        for (int si = 0; si < mat.shader.GetPropertyCount(); si++)
        {
            if (mat.shader.GetPropertyType(si) != ShaderPropertyType.Color)
                continue;

            var propName = mat.shader.GetPropertyName(si);
            result[propName] = mat.GetColor(propName);
        }
        return result;
    }

    private void LogWhiteMaterialDiagnostics(string partName, List<WhiteMaterialDiagnostic> diagnostics)
    {
        if (diagnostics == null || diagnostics.Count == 0)
            return;

        if (EnableWhiteMaterialCatalogCandidates)
            FillCatalogCandidateCache(diagnostics);

        Debug.LogWarning($"[CharLoader][WHITE_MAT_SUMMARY] part={partName}, materialsWithoutMainTex={diagnostics.Count}. These are diagnostic logs only; no mesh/material recovery was applied.");

        int count = Mathf.Min(diagnostics.Count, 24);
        for (int i = 0; i < count; i++)
        {
            var d = diagnostics[i];
            var candidates = EnableWhiteMaterialCatalogCandidates && _catalogCandidateLogCache.TryGetValue(d.catalogKey, out var cachedCandidates)
                ? cachedCandidates
                : "(disabled)";
            Debug.LogWarning($"[CharLoader][WHITE_MAT] part={d.part}, renderer={d.rendererName}, mat={d.materialName}, srcShader={d.sourceShader}, dstShader={d.destShader}, textures={d.textureLog}, colors={d.colorLog}, catalogCandidates={candidates ?? "(none)"}");
        }

        if (diagnostics.Count > count)
            Debug.LogWarning($"[CharLoader][WHITE_MAT] Omitted {diagnostics.Count - count} additional white material diagnostics for '{partName}' to keep the Console usable.");
    }

    private void FillCatalogCandidateCache(List<WhiteMaterialDiagnostic> diagnostics)
    {
        var pending = new Dictionary<string, List<string>>();
        foreach (var d in diagnostics)
        {
            if (string.IsNullOrEmpty(d.catalogKey) || _catalogCandidateLogCache.ContainsKey(d.catalogKey))
                continue;

            pending[d.catalogKey] = BuildCatalogSearchTerms(d.catalogKey);
            _catalogCandidateLogCache[d.catalogKey] = "(none)";
        }

        if (pending.Count == 0)
            return;

        if (!File.Exists(AssetCatalogPath))
        {
            Debug.LogWarning($"[CharLoader][WHITE_MAT] Asset catalog not found: {AssetCatalogPath}");
            return;
        }

        var matches = new Dictionary<string, List<string>>();
        foreach (var key in pending.Keys)
            matches[key] = new List<string>();

        try
        {
            foreach (var line in File.ReadLines(AssetCatalogPath))
            {
                if (string.IsNullOrEmpty(line))
                    continue;

                string lower = line.ToLowerInvariant();
                bool isUsefulType = lower.StartsWith("texture2d\t") || lower.StartsWith("material\t");
                if (!isUsefulType)
                    continue;

                foreach (var pair in pending)
                {
                    var list = matches[pair.Key];
                    if (list.Count >= 8)
                        continue;

                    if (!CatalogLineMatches(lower, pair.Value))
                        continue;

                    list.Add(line);
                }
            }
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[CharLoader][WHITE_MAT] Failed to scan asset catalog: {ex.Message}");
            return;
        }

        foreach (var pair in matches)
        {
            if (pair.Value.Count > 0)
                _catalogCandidateLogCache[pair.Key] = string.Join(" | ", pair.Value);
        }
    }

    private static bool CatalogLineMatches(string lowerLine, List<string> terms)
    {
        foreach (var term in terms)
        {
            if (!string.IsNullOrEmpty(term) && lowerLine.Contains(term))
                return true;
        }
        return false;
    }

    private static string BuildCatalogLookupKey(string materialName)
    {
        if (string.IsNullOrEmpty(materialName))
            return "";

        var key = materialName.ToLowerInvariant();
        key = key.Replace("(instance)", "");
        key = key.Trim();
        return key;
    }

    private static List<string> BuildCatalogSearchTerms(string catalogKey)
    {
        var terms = new List<string>();
        AddCatalogTerm(terms, catalogKey);

        if (catalogKey.StartsWith("m_"))
        {
            var noPrefix = catalogKey.Substring(2);
            AddCatalogTerm(terms, noPrefix);
            AddCatalogTerm(terms, "t_" + noPrefix);
        }

        int underscore = catalogKey.LastIndexOf('_');
        if (underscore > 4)
            AddCatalogTerm(terms, catalogKey.Substring(0, underscore));

        return terms;
    }

    private static void AddCatalogTerm(List<string> terms, string term)
    {
        if (string.IsNullOrEmpty(term) || term.Length < 4)
            return;

        if (!terms.Contains(term))
            terms.Add(term);
    }

    private static string ColorToLog(Color c)
    {
        return $"({c.r:0.###},{c.g:0.###},{c.b:0.###},{c.a:0.###})";
    }

    static string StripPrefix(string name)
    {
        if (name.StartsWith("_")) return name.Substring(1);
        return name;
    }
}

// FORCE_REBUILD_FACE_BIND 2026-07-21t-eye-high-alpha-mask
// Preferred path reparents face_boneGp under body Head with a captured
// body-relative rest offset. This follower re-applies that offset each frame
// so humanoid retarget / late body motion cannot leave the face behind.
public sealed class PrismFaceBoneFollower : MonoBehaviour
{
    Transform _followRoot;
    Transform _bodyHead;
    bool _hasRestLocal;
    Vector3 _restLocalPosition;
    Quaternion _restLocalRotation = Quaternion.identity;
    Vector3 _restLocalScale = Vector3.one;

    public void Configure(Transform followRoot, Transform bodyHead)
    {
        Configure(followRoot, bodyHead, Matrix4x4.identity, Vector3.one, captureFromCurrent: true);
    }

    public void Configure(Transform followRoot, Transform bodyHead, Matrix4x4 restLocalMatrix, Vector3 restLocalScale)
    {
        Configure(followRoot, bodyHead, restLocalMatrix, restLocalScale, captureFromCurrent: false);
    }

    void Configure(Transform followRoot, Transform bodyHead, Matrix4x4 restLocalMatrix, Vector3 restLocalScale, bool captureFromCurrent)
    {
        _followRoot = followRoot;
        _bodyHead = bodyHead;
        enabled = _followRoot != null && _bodyHead != null;
        if (!enabled)
            return;

        if (captureFromCurrent || !_hasRestLocal)
        {
            if (captureFromCurrent)
            {
                // Capture body-relative rest so we never hard-copy body Head TRS
                // onto a corrective face node.
                var m = _bodyHead.worldToLocalMatrix * _followRoot.localToWorldMatrix;
                _restLocalPosition = m.GetColumn(3);
                _restLocalRotation = m.rotation;
                var lossy = _followRoot.lossyScale;
                var bodyLossy = _bodyHead.lossyScale;
                _restLocalScale = new Vector3(
                    SafeScale(lossy.x, bodyLossy.x),
                    SafeScale(lossy.y, bodyLossy.y),
                    SafeScale(lossy.z, bodyLossy.z));
            }
            else
            {
                _restLocalPosition = restLocalMatrix.GetColumn(3);
                _restLocalRotation = restLocalMatrix.rotation;
                _restLocalScale = restLocalScale == Vector3.zero ? Vector3.one : restLocalScale;
            }
            _hasRestLocal = true;
        }

        ApplyNow();
    }

    public void ApplyNow()
    {
        if (_followRoot == null || _bodyHead == null || !_hasRestLocal)
            return;

        // Keep the follow root under body Head when possible; otherwise write
        // the equivalent world pose from bodyHead * restLocal.
        if (_followRoot.parent != _bodyHead)
            _followRoot.SetParent(_bodyHead, true);

        _followRoot.localPosition = _restLocalPosition;
        _followRoot.localRotation = _restLocalRotation;
        _followRoot.localScale = _restLocalScale;
    }

    void LateUpdate()
    {
        ApplyNow();
    }

    static float SafeScale(float num, float den)
    {
        if (Mathf.Abs(den) < 1e-8f)
            return 1f;
        return num / den;
    }
}

// Preserve FaceAnimation's transform paths and move the complete imported
// facial rig as one unit AFTER the body playable graph evaluates.
// AnimationPlayer is 9100 (body Evaluate). This must run later or the face
// freezes in rest while the neck/head bone keeps moving.
[DefaultExecutionOrder(9200)]
public sealed class PrismFaceRigFollower : MonoBehaviour
{
    Transform _rigRoot;
    Transform _localFaceHead;
    Transform _bodyHead;
    Matrix4x4 _bodyToRig = Matrix4x4.identity;
    bool _hasRestBinding;
    (Transform bone, Vector3 position, Quaternion rotation, Vector3 scale)[] _exportRestPose;
    (SkinnedMeshRenderer renderer, float[] weights)[] _exportRestShapes;
    public Vector3 FaceForward => _localFaceHead != null ? _localFaceHead.forward : transform.forward;

    public void Configure(Transform rigRoot, Transform localFaceHead, Transform bodyHead)
    {
        var retainedRig = _hasRestBinding && _rigRoot == rigRoot && _localFaceHead == localFaceHead;
        _rigRoot = rigRoot;
        _localFaceHead = localFaceHead;
        _bodyHead = bodyHead;
        enabled = _rigRoot != null && _localFaceHead != null && _bodyHead != null;
        if (!enabled)
            return;

        // Facial Head and humanoid Head use different authored axes.
        // Keep the full FBX root's body-relative rest matrix; aligning the two
        // Head transforms directly would rotate the entire face sideways.
        // On outfit replacement this same FBX root still holds the previous
        // animated world pose. Recalibrating from it accumulates that head
        // motion as a new rest offset (18 degrees per swap in the regression).
        // Transfer the original rig-relative binding to the new body Head.
        if (!retainedRig)
        {
            _bodyToRig = _bodyHead.worldToLocalMatrix * _rigRoot.localToWorldMatrix;
            _exportRestPose = _rigRoot.GetComponentsInChildren<Transform>(true)
                .Where(bone => bone != _rigRoot)
                .Select(bone => (bone, bone.localPosition, bone.localRotation, bone.localScale))
                .ToArray();
            _exportRestShapes = _rigRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true)
                .Where(renderer => renderer.sharedMesh != null && renderer.sharedMesh.blendShapeCount != 0)
                .Select(renderer => (renderer, Enumerable.Range(0, renderer.sharedMesh.blendShapeCount)
                    .Select(renderer.GetBlendShapeWeight).ToArray()))
                .ToArray();
            _hasRestBinding = true;
        }
        ApplyNow();
        Debug.Log(
            $"[CharLoader] PrismFaceRigFollower configured: rig='{_rigRoot.name}', " +
            $"faceHead='{_localFaceHead.name}', bodyHead='{_bodyHead.name}', " +
            $"parent='{(_rigRoot.parent != null ? _rigRoot.parent.name : "<null>")}'");
    }

    public void ApplyNow()
    {
        if (_rigRoot == null || _localFaceHead == null || _bodyHead == null)
            return;

        // World glue: bodyHead * restOffset. Works whether the head prefab
        // root sits under CharacterModel or is parented elsewhere.
        ApplyBinding(_rigRoot, _bodyHead);
    }

    internal void ApplyRestToExport(IReadOnlyDictionary<Transform, Transform> clones)
    {
        if (!_hasRestBinding || _rigRoot == null || _bodyHead == null)
            return;
        foreach (var (bone, position, rotation, scale) in _exportRestPose)
        {
            if (bone == null)
                continue;
            var copy = clones[bone];
            copy.SetLocalPositionAndRotation(position, rotation);
            copy.localScale = scale;
        }
        foreach (var (renderer, weights) in _exportRestShapes)
        {
            if (renderer == null)
                continue;
            var copy = clones[renderer.transform].GetComponent<SkinnedMeshRenderer>();
            for (var i = 0; i < weights.Length; i++)
                copy.SetBlendShapeWeight(i, weights[i]);
        }
        var rigRoot = clones[_rigRoot];
        var bodyHead = clones[_bodyHead];
        ApplyBinding(rigRoot, bodyHead);
        rigRoot.SetParent(bodyHead, worldPositionStays: true);
    }

    void ApplyBinding(Transform rigRoot, Transform bodyHead)
    {
        var desiredWorld = bodyHead.localToWorldMatrix * _bodyToRig;
        var local = rigRoot.parent != null
            ? rigRoot.parent.worldToLocalMatrix * desiredWorld : desiredWorld;
        rigRoot.SetLocalPositionAndRotation(local.GetColumn(3), local.rotation);
        rigRoot.localScale = local.lossyScale;
    }

    void LateUpdate()
    {
        ApplyNow();
    }
}
