using System.Collections.Generic;
using System.Collections;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEngine;

public sealed partial class ViewerUI : MonoBehaviour
{
    public static bool PointerOverUi { get; private set; }

    private Vector2 _charScroll, _hairScroll, _bodyScroll, _accessoryScroll, _animScroll, _sceneScroll;
    private string _selectedChar;
    private List<string> _charIds = new();
    private bool _dbReady;

    private List<CharacterDatabase.BundleEntry> _heads = new();
    private List<CharacterDatabase.BundleEntry> _hairs = new();
    private List<CharacterDatabase.BundleEntry> _bodies = new();
    private List<CharacterDatabase.BundleEntry> _accessories = new();
    private List<CharacterDatabase.BundleEntry> _liveAnimationEntries = new();
    private bool _liveAnimationCatalogReady;
    private sealed class ClassifiedAnimation
    {
        public CharacterDatabase.BundleEntry entry;
        public string displayName;
        public string loadName;
        public float length;
        public bool humanMotion;
    }
    private readonly List<ClassifiedAnimation> _shortAnimations = new();
    private readonly List<ClassifiedAnimation> _longAnimations = new();
    private readonly List<ClassifiedAnimation> _liveAnimations = new();
    private readonly List<ClassifiedAnimation> _lipAnimations = new();
    private int _animationRoleRevision = -1;
    private Coroutine _animationClassifier;
    private Coroutine _defaultPartLoader;
    private Coroutine _manualPartLoader;
    private string _pendingCharacterId;
    private float _pendingCharacterApplyAt;
    private int _partsLoadGeneration;
    private int _animationClassifyDone;
    private int _animationClassifyTotal;
    private int _ignoredAnimationCount;
    private bool _animationClassificationReady;
    private int _animationDurationTab;
    private string _animationSearch = "";
    private const float LongAnimationSeconds = 10f;
    private const int ScenePageSize = 60;

    private int _selectedHair = -1;
    private int _selectedBody = -1;
    private string _autoLoadedAccessoryBodyKey = "";
    private string _autoLoadedAccessorySignatureKey = "";
    private readonly HashSet<int> _selectedAccessories = new();
    private string _playingAnim = "";
    private float _playingAnimLength;
    private bool _playingAnimHuman;
    private bool _hairVisible = true;
    private bool _bodyVisible = true;
    private bool _accessoryVisible = true;
    private int _rightTab = 2;
    private Vector2 _expressionScroll;
    private int _bodySourceTab;
    private string _characterSearch = "";
    private string _hairSearch = "";
    private string _bodySearch = "";
    private string _accessorySearch = "";
    private int _partViewMode = 0;
    private bool _settingsOpen;
    private string _exportStatus = "";
    private bool _exportBusy;
    private string _toastMessage = "";
    private float _toastStartedAt;
    private float _toastUntil;
    private bool _toastSuccess;
    private System.Collections.IEnumerator _pendingExport;
    private Coroutine _exportCoroutine;
    private bool _autoExportRequested;
    private bool _autoExportStarted;
    private string _autoExportCharacterId;
    private Coroutine _autoExportRoutine;
    private Light _previewLight;
    private bool _manualSceneLighting;
    private const bool DefaultGameWardrobeLighting = true;
    private bool _gameWardrobeLighting = DefaultGameWardrobeLighting;
    private readonly PrismWardrobeLighting _wardrobeLighting = new();
    // Frame1158 game's CharacterOutline cb0[5] light direction is
    // (0.321394, 0.766044, -0.556670), which maps to this viewer rotation.
    private float _lightYaw = -30f;
    private float _lightPitch = 50f;
    private float _lightIntensity = 1.45f;
    private float _ambientIntensity = 0.92f;
    private float _sceneFillIntensity = 12f;
    private float _sceneRimIntensity = 0.55f;
    private Color _lightColor = Color.white;
    private static readonly string[] RightTabs = { "脸部", "发型", "服装", "配件", "动画", "MV", "灯光", "部件" };
    private static readonly string[] PartViewTabs = { "网格", "列表" };
    private const bool AutoLoadDefaultPartsOnCharacterSwitch = true; // auto load body/head/hair after character pick
    // Auto-loading every coordinate accessory multiplies bundle loads and freezes character switch.
    private const bool AutoLoadCoordinateAccessoriesOnCharacterSwitch = false;
    private const bool AutoLoadHairAccessoriesOnCharacterSwitch = true;

    // Icon thumbnails
    [Header("Icon Map")]
    public string iconMapPath = "PrismData/prism_icon_map.json";
    private Dictionary<string, List<IconEntry>> _dressIconMap = new();
    private Dictionary<string, List<IconEntry>> _productIconMapByCharacter = new();
    private Dictionary<string, Texture2D> _iconCache = new();
    private readonly Queue<IconEntry> _iconQueue = new();
    private readonly HashSet<string> _iconPending = new();
    private readonly HashSet<string> _iconFailed = new();
    private Coroutine _iconPump;
    internal bool IsCharacterLoadPending => !string.IsNullOrEmpty(_pendingCharacterId) ||
        _defaultPartLoader != null || _manualPartLoader != null;
    internal bool IsIconLoadPending => _iconPump != null || _iconQueue.Count > 0;
    private Dictionary<string, IconEntry> _dressColorTextureIndex = new(System.StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, PreviewPrefabCandidate> _previewPrefabMapByIcon = new(System.StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, List<CostumeMasterEntry>> _costumeMasterByPrefab = new(System.StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, HairstyleMasterEntry> _hairstyleMasterByPrefab = new(System.StringComparer.OrdinalIgnoreCase);
    private List<BodyPreviewLink> _bodyPreviewLinks = new();
    private bool _iconMapLoaded;
    private bool _dressColorTextureIndexLoaded;
    private bool _previewPrefabMapLoaded;
    private bool _costumeMasterMapLoaded;
    private bool _hairstyleMasterMapLoaded;

    [System.Serializable]
    struct IconEntry { public string name; public string file; }

    sealed class PreviewPrefabCandidate
    {
        public string iconName;
        public string iconBundle;
        public string prefab;
        public string prefabBundle;
        public int score;
    }

    sealed class BodyPreviewLink
    {
        public IconEntry icon;
        public PreviewPrefabCandidate candidate;
        public CostumeMasterEntry master;
        public int bodyIndex;
    }

    sealed class CostumeMasterEntry
    {
        public string costumeId;
        public string characterId;
        public string resourceId;
        public string prefabName;
        public string iconName;
        public string iconBundle;
        public string source;
    }

    sealed class HairstyleMasterEntry
    {
        public string prefabName;
        public string prefabBundle;
        public string charId;
        public string hairNum;
        public string variant;
        public string iconName;
        public string iconBundle;
        public string matchMethod;
    }

    private GUIStyle _btnStyle, _primaryBtnStyle, _segmentStyle, _segmentSelectedStyle, _toggleStyle;
    private GUIStyle _lblStyle, _boxStyle, _headerStyle, _smallStyle, _panelStyle, _toolbarStyle, _searchStyle;
    private GUIStyle _progressLabelStyle, _emptyStateStyle, _toastStyle;
    private bool _stylesInit;

    void Update()
    {
        if (_gameWardrobeLighting || _wardrobeLighting.IsActive)
        {
            var camera = GetWardrobeLightingCamera();
            if (camera != null ? !_wardrobeLighting.ActiveFor(camera) : _wardrobeLighting.IsActive)
                RefreshSceneLighting();
        }
        TrackOutfitLoadFrame();
#if UNITY_EDITOR
        SampleOutfitProfileFrame();
#endif
        UpdateSdPreview();
        if (!_sdMode) UpdateWardrobeFacing();
        if (_iconPump == null && _iconQueue.Count > 0)
            _iconPump = StartCoroutine(PumpIconQueue());
        // Character changes are expensive (body + head + hair + physics). Merge
        // rapid list clicks and only execute the final selection so the main
        // thread cannot queue several full character rebuilds back-to-back.
        if (!string.IsNullOrEmpty(_pendingCharacterId) &&
            Time.unscaledTime >= _pendingCharacterApplyAt &&
            _defaultPartLoader == null && _manualPartLoader == null)
        {
            var id = _pendingCharacterId;
            _pendingCharacterId = null;
            _selectedChar = id;
            MagicaClothRuntimeActivator.CurrentCharacterId = id;
            RefreshParts();
        }

        if (_pendingExport != null && _exportCoroutine == null)
        {
            var pending = _pendingExport;
            _pendingExport = null;
            // Start on Update (not inside OnGUI) so the first progress frame paints.
            _exportCoroutine = StartCoroutine(RunExport(pending));
        }

        if (_autoExportRequested && !_autoExportStarted &&
            !_exportBusy && !FbxExporter.IsExportBusy &&
            _defaultPartLoader == null &&
            CharacterLoader.Instance != null &&
            CharacterLoader.Instance.CurrentModel != null)
        {
            _autoExportStarted = true;
            _autoExportRoutine = StartCoroutine(AutoPlayAndExportRoutine());
        }

        if (Input.GetKeyDown(KeyCode.F8))
        {
            var path = GameRenderParity.DumpViewerSideSnapshot(
                CharacterLoader.Instance != null ? CharacterLoader.Instance.CurrentCharacterId : "snapshot");
            _exportStatus = "Parity dump → " + path;
            Debug.Log("[UI] F8 GameRenderParity dump: " + path);
        }

        if (!_dbReady)
        {
            var db = CharacterDatabase.Instance;
            if (db != null && db.IsLoaded)
            {
                var invalidCharIds = db.ByCharacter.Keys.Where(x => !CharacterDatabase.IsValidCharId(x)).ToList();
                if (invalidCharIds.Count > 0)
                    Debug.LogWarning($"[UI] Ignored invalid character ids: {string.Join(", ", invalidCharIds)}");

                _charIds = db.ByCharacter.Keys
                    .Where(CharacterDatabase.IsValidCharId)
                    .OrderBy(x => int.TryParse(x, out var n) ? n : int.MaxValue)
                    .ToList();
                _dbReady = true;
                EnsurePreviewLight();
                LoadIconMap();
                LoadItemThumbnailMap();
                LoadCostumeSetThumbnails();
                Debug.Log($"[UI] Ready, {_charIds.Count} chars (auto-load body/head/hair on select)");
                if (BundleManager.Instance != null) BundleManager.Instance.BeginPreloadDepMap();
                var autoExportArg = GetCommandLineArgument("-prismAutoExport");
                if (autoExportArg != null)
                {
                    _autoExportRequested = true;
                    // An unattended export is expected to produce a complete
                    // Blender-playable clip.  The short 20 s mode is useful
                    // for manual UI smoke tests, but it must never silently
                    // truncate the file produced by -prismAutoExport.
                    var quickAutoExport = GetCommandLineArgument("-prismAutoExportQuick") != null;
                    FbxExporter.BakeFullAnimation = !quickAutoExport;
                    // Automated parity exports retain every 60 Hz preview/
                    // physics frame.  Downsampling secondary motion to 30 Hz
                    // visibly changes fast hair and skirt arcs in Blender.
                    FbxExporter.BakeFps = 60;
                    if (quickAutoExport)
                        Debug.LogWarning("[UI] -prismAutoExportQuick enabled: baking only the configured quick prefix");
                    // The verified 019_FuySOS clip is Fuyuko (character 18).
                    // Its song number is 019, which is easy to mistake for
                    // character id 19 (Mei).  Auto-export must use the same
                    // character as the clip or the dress/hair prefab is a
                    // completely different model.
                    var requestedCharacter = autoExportArg;
                    if (string.Equals(requestedCharacter, "19", System.StringComparison.OrdinalIgnoreCase) &&
                        _charIds.Contains("18"))
                    {
                        Debug.LogWarning("[UI] -prismAutoExport 19 refers to song 019_FuySOS; using character 18 (Fuyuko) for parity");
                        requestedCharacter = "18";
                    }
                    _autoExportCharacterId = _charIds.Contains(requestedCharacter)
                        ? requestedCharacter
                        : (_charIds.Contains("18") ? "18" : _charIds.FirstOrDefault());
                    if (!string.IsNullOrEmpty(_autoExportCharacterId))
                    {
                        _selectedChar = _autoExportCharacterId;
                        RefreshParts();
                        Debug.Log($"[UI] Auto-export requested for character {_selectedChar}");
                    }
                }
                // Freeze-safe: do not auto-select first character or load parts on Play
                // unless the explicit -prismAutoExport command-line mode is used.
            }
        }
    }

    IEnumerator AutoPlayAndExportRoutine()
    {
        // 019_FuySOS is the verified Live clip used by the export parity path.
        // Wait for the asynchronous bundle load before starting the FBX bake.
        if (AnimationPlayer.Instance != null)
            AnimationPlayer.Instance.PlayAsync("QMBZICCZPBSFEOK47R2ASUXF64", "019_FuySOS");

        for (var i = 0; i < 900; i++)
        {
            if (AnimationPlayer.Instance != null && AnimationPlayer.Instance.CurrentClip != null)
                break;
            yield return null;
        }
        yield return new WaitForSecondsRealtime(0.5f);

        // CharacterLoader resumes its game-style Magica activation after the
        // body/head/hair coroutines finish.  CurrentModel becomes non-null
        // before that stagger completes, so starting export here can capture a
        // partial renderer/skeleton set.  Wait for the runner to finish and
        // require a stable renderer count for a few frames before baking.
        var stableFrames = 0;
        var stableRendererCount = -1;
        for (var i = 0; i < 600; i++)
        {
            var model = CharacterLoader.Instance != null
                ? CharacterLoader.Instance.CurrentModel
                : null;
            var runner = model != null ? model.GetComponent<MagicaActivationRunner>() : null;
            var ready = model != null && _defaultPartLoader == null &&
                        _manualPartLoader == null &&
                        (runner == null || !runner.IsRunning);
            var rendererCount = ready && model != null
                ? model.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length
                : -1;
            if (ready && rendererCount > 0 && rendererCount == stableRendererCount)
                stableFrames++;
            else
            {
                stableRendererCount = rendererCount;
                stableFrames = ready && rendererCount > 0 ? 1 : 0;
            }
            if (stableFrames >= 24)
                break;
            yield return null;
        }

        if (CharacterLoader.Instance != null && CharacterLoader.Instance.CurrentModel != null)
        {
            _exportStatus = "Auto exporting Blender-ready FBX...";
            Debug.Log($"[UI] Auto-export source settled: SMR=" +
                      CharacterLoader.Instance.CurrentModel.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length);
            ExportCurrentModelFbx(exportAnimation: true);
        }
        _autoExportRoutine = null;
    }

    static string GetCommandLineArgument(string name)
    {
        var args = System.Environment.GetCommandLineArgs();
        for (var i = 0; i < args.Length; i++)
        {
            if (!string.Equals(args[i], name, System.StringComparison.OrdinalIgnoreCase))
                continue;
            if (i + 1 < args.Length && !args[i + 1].StartsWith("-", System.StringComparison.Ordinal))
                return args[i + 1];
            return "19";
        }
        return null;
    }

    void LoadIconMap()
    {
        if (_iconMapLoaded) return;
        var resolvedIconMapPath = PrismDataPaths.Resolve(iconMapPath);
        if (!File.Exists(resolvedIconMapPath)) { Debug.LogWarning($"[UI] Icon map not found: {resolvedIconMapPath}"); return; }

        var json = File.ReadAllText(resolvedIconMapPath);
        var rawMap = ParseIconJson(json);
        BuildDressIconMapFromJson(rawMap);
        _iconMapLoaded = true;
        Debug.Log($"[UI] Icon map loaded, {_dressIconMap.Count} dress icons from JSON");
    }

    void EnsurePreviewPrefabMapLoaded()
    {
        if (_previewPrefabMapLoaded) return;
        _previewPrefabMapLoaded = true;
        _previewPrefabMapByIcon.Clear();

        var projectRoot = Directory.GetParent(Application.dataPath)?.FullName;
        if (string.IsNullOrEmpty(projectRoot))
            return;

        var path = Path.Combine(projectRoot, "reverse_out", "preview_icon_to_prefab_candidates.csv");
        if (!File.Exists(path))
        {
            Debug.LogWarning($"[UI] Preview->prefab map not found: {path}. Run tools/build_preview_prefab_map.py first.");
            return;
        }

        var lines = File.ReadAllLines(path);
        if (lines.Length <= 1)
            return;

        var headers = SplitCsvLine(lines[0]);
        int Col(string name) => headers.FindIndex(x => string.Equals(x, name, System.StringComparison.OrdinalIgnoreCase));
        var iconNameCol = Col("icon_name");
        var iconBundleCol = Col("icon_bundle");
        var rankCol = Col("rank");
        var scoreCol = Col("score");
        var partCol = Col("part");
        var prefabCol = Col("prefab");
        var prefabBundleCol = Col("prefab_bundle");
        if (iconNameCol < 0 || rankCol < 0 || scoreCol < 0 || partCol < 0 || prefabCol < 0 || prefabBundleCol < 0)
        {
            Debug.LogWarning($"[UI] Preview->prefab map has unexpected columns: {path}");
            return;
        }

        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var cells = SplitCsvLine(lines[i]);
            string Cell(int index) => index >= 0 && index < cells.Count ? cells[index] : "";
            if (!string.Equals(Cell(partCol), "dress", System.StringComparison.OrdinalIgnoreCase))
                continue;
            if (!int.TryParse(Cell(rankCol), out var rank) || rank != 1)
                continue;
            if (!int.TryParse(Cell(scoreCol), out var score) || score < 100)
                continue;

            var iconName = Cell(iconNameCol);
            var prefabBundle = Cell(prefabBundleCol);
            if (string.IsNullOrEmpty(iconName) || string.IsNullOrEmpty(prefabBundle))
                continue;

            _previewPrefabMapByIcon[iconName] = new PreviewPrefabCandidate
            {
                iconName = iconName,
                iconBundle = Cell(iconBundleCol),
                prefab = Cell(prefabCol),
                prefabBundle = prefabBundle,
                score = score
            };
        }

        Debug.Log($"[UI] Preview->prefab map loaded: {_previewPrefabMapByIcon.Count} strong dress links");
    }

    void EnsureDressColorTextureIndexLoaded()
    {
        if (_dressColorTextureIndexLoaded) return;
        _dressColorTextureIndexLoaded = true;
        _dressColorTextureIndex.Clear();

        var path = PrismDataPaths.Resolve("PrismData/prism_dress_col_texture_index.tsv");
        if (!File.Exists(path))
        {
            Debug.LogWarning($"[UI] Dress texture index not found: {path}");
            return;
        }

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var parts = line.Split('\t');
            if (parts.Length < 3) continue;
            if (!string.Equals(parts[0], "Texture2D", System.StringComparison.OrdinalIgnoreCase))
                continue;

            var name = parts[1];
            var bundle = parts[2];
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(bundle))
                continue;

            if (!_dressColorTextureIndex.ContainsKey(name))
                _dressColorTextureIndex[name] = new IconEntry { name = name, file = bundle };
        }

        Debug.Log($"[UI] Dress color texture index loaded: {_dressColorTextureIndex.Count}");
    }

    void EnsureCostumeMasterMapLoaded()
    {
        if (_costumeMasterMapLoaded) return;
        _costumeMasterMapLoaded = true;
        _costumeMasterByPrefab.Clear();

        var path = PrismDataPaths.Resolve("PrismData/prism_costume_master_map.tsv");
        if (!File.Exists(path))
        {
            Debug.LogWarning($"[UI] Costume master map not found: {path}. Dump game MasterData first; product_icon_10 is ProduceIdolPiece, not costume.");
            return;
        }

        var lines = File.ReadAllLines(path);
        if (lines.Length <= 1)
            return;

        var headers = lines[0].Split('\t').Select(x => x.Trim()).ToList();
        int Col(params string[] names)
        {
            foreach (var name in names)
            {
                var index = headers.FindIndex(x => string.Equals(x, name, System.StringComparison.OrdinalIgnoreCase));
                if (index >= 0) return index;
            }
            return -1;
        }

        var costumeIdCol = Col("costume_id", "MstCostumeId", "Id");
        var characterIdCol = Col("character_id", "MstCharacterInfoId", "chara_id");
        var resourceIdCol = Col("resource_id", "ResourceId", "MstCostumeResourceId");
        var prefabNameCol = Col("prefab_name", "PrefabName", "prefab");
        var iconNameCol = Col("icon_name", "IconName", "icon");
        var iconBundleCol = Col("icon_bundle", "IconBundle", "icon_file", "iconFile");
        var sourceCol = Col("source", "Source");

        if (costumeIdCol < 0 || resourceIdCol < 0 || prefabNameCol < 0)
        {
            Debug.LogWarning($"[UI] Costume master map has unexpected columns: {path}");
            return;
        }

        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var cells = lines[i].Split('\t');
            string Cell(int index) => index >= 0 && index < cells.Length ? cells[index].Trim() : "";

            var prefabName = Path.GetFileName(Cell(prefabNameCol));
            if (string.IsNullOrEmpty(prefabName))
                continue;
            if (!prefabName.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase))
                prefabName += ".prefab";

            var source = Cell(sourceCol);
            if (!string.Equals(source, "game_master", System.StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(source, "runtime_master", System.StringComparison.OrdinalIgnoreCase))
                continue;

            var entry = new CostumeMasterEntry
            {
                costumeId = Cell(costumeIdCol),
                characterId = Cell(characterIdCol),
                resourceId = Cell(resourceIdCol),
                prefabName = prefabName,
                iconName = Cell(iconNameCol),
                iconBundle = Cell(iconBundleCol),
                source = source
            };

            if (!_costumeMasterByPrefab.TryGetValue(prefabName, out var list))
            {
                list = new List<CostumeMasterEntry>();
                _costumeMasterByPrefab[prefabName] = list;
            }
            list.Add(entry);
        }

        var recordCount = _costumeMasterByPrefab.Values.Sum(list => list.Count);
        Debug.Log($"[UI] Costume master map loaded: {_costumeMasterByPrefab.Count} prefabs, {recordCount} records");
    }

    void EnsureHairstyleMasterMapLoaded()
    {
        if (_hairstyleMasterMapLoaded) return;
        _hairstyleMasterMapLoaded = true;
        _hairstyleMasterByPrefab.Clear();

        var path = PrismDataPaths.Resolve("PrismData/prism_hairstyle_master_map.tsv");
        if (!File.Exists(path))
        {
            Debug.LogWarning($"[UI] Hairstyle master map not found: {path}. Run build_hair_icon_index.py first.");
            return;
        }

        var lines = File.ReadAllLines(path);
        if (lines.Length <= 1)
            return;

        var headers = lines[0].Split('\t').Select(x => x.Trim()).ToList();
        int Col(params string[] names)
        {
            foreach (var name in names)
            {
                var index = headers.FindIndex(x => string.Equals(x, name, System.StringComparison.OrdinalIgnoreCase));
                if (index >= 0) return index;
            }
            return -1;
        }

        var prefabCol = Col("prefab_name", "PrefabName", "prefab");
        var prefabBundleCol = Col("prefab_bundle", "PrefabBundle");
        var charCol = Col("char_id", "CharId", "char");
        var hairNumCol = Col("hair_num", "HairNum");
        var variantCol = Col("variant", "Variant");
        var iconNameCol = Col("icon_name", "IconName", "icon");
        var iconBundleCol = Col("icon_bundle", "IconBundle", "icon_file", "iconFile");

        if (prefabCol < 0)
        {
            Debug.LogWarning($"[UI] Hairstyle master map has unexpected columns: {path}");
            return;
        }

        for (var i = 1; i < lines.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(lines[i])) continue;
            var cells = lines[i].Split('\t');
            string Cell(int index) => index >= 0 && index < cells.Length ? cells[index].Trim() : "";

            var prefabName = Cell(prefabCol);
            if (string.IsNullOrEmpty(prefabName)) continue;
            if (!prefabName.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase))
                prefabName += ".prefab";

            var iconName = Cell(iconNameCol);
            var iconBundle = Cell(iconBundleCol);
            if (string.IsNullOrEmpty(iconName) || string.IsNullOrEmpty(iconBundle))
                continue;

            var entry = new HairstyleMasterEntry
            {
                prefabName = prefabName,
                prefabBundle = Cell(prefabBundleCol),
                charId = Cell(charCol),
                hairNum = Cell(hairNumCol),
                variant = Cell(variantCol),
                iconName = iconName,
                iconBundle = iconBundle,
                matchMethod = ""
            };

            _hairstyleMasterByPrefab[prefabName] = entry;
        }

        Debug.Log($"[UI] Hairstyle master map loaded: {_hairstyleMasterByPrefab.Count} hair prefabs with icons");
    }

    static List<string> SplitCsvLine(string line)
    {
        var result = new List<string>();
        if (line == null) return result;

        var value = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    value.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
                continue;
            }

            if (c == ',' && !quoted)
            {
                result.Add(value.ToString());
                value.Length = 0;
                continue;
            }

            value.Append(c);
        }
        result.Add(value.ToString());
        return result;
    }

    void BuildDressIconMapFromJson(Dictionary<string, List<IconEntry>> rawMap)
    {
        _dressIconMap.Clear();
        _productIconMapByCharacter.Clear();
        var costumeIconPattern = new Regex(@"(?:product_)?icon_24_(\d{7})", RegexOptions.IgnoreCase);
        int found = 0;

        foreach (var charEntry in rawMap)
        {
            var charId = NormalizeTwoDigitId(charEntry.Key);
            if (!_productIconMapByCharacter.ContainsKey(charId))
                _productIconMapByCharacter[charId] = new List<IconEntry>();

            foreach (var entry in charEntry.Value)
            {
                var m = costumeIconPattern.Match(entry.name);
                if (!m.Success) continue;

                var digits = m.Groups[1].Value;
                if (digits.Length < 4) continue;

                _productIconMapByCharacter[charId].Add(entry);

                var dressId = digits.Substring(0, 4);
                if (!_dressIconMap.ContainsKey(dressId))
                    _dressIconMap[dressId] = new List<IconEntry>();
                _dressIconMap[dressId].Add(entry);
                found++;
            }
        }
        Debug.Log($"[UI] Built costume icon map: {_dressIconMap.Count} resource IDs, {found} product_icon_24 entries");
    }

    // Icon lookup helpers.
    // prism_icon_map.json mainly contains product/card-style icons. Those are not a
    // safe universal thumbnail source for Face/Hair/Body, so UI only displays them
    // when the current part can be matched strictly. Wrong thumbnails are worse
    // than placeholders here.

    static string ExtractIconIdFromEntry(CharacterDatabase.BundleEntry entry)
    {
        if (entry.containers != null)
        {
            var rx = new Regex(@"m_(?:dress|head|hair|body)_0?(\d{2,4})");
            foreach (var c in entry.containers)
            {
                var m = rx.Match(c);
                if (m.Success)
                {
                    var val = m.Groups[1].Value;
                    // pad to 4 digits if needed (e.g. "211" -> "0211")
                    if (val.Length == 3) return "0" + val;
                    return val;
                }
            }
        }
        // fallback: try to extract 7-digit number from file name 鈫?take first 4
        if (!string.IsNullOrEmpty(entry.file))
        {
            var m7 = Regex.Match(entry.file, @"(\d{7})");
            if (m7.Success) return m7.Groups[1].Value.Substring(0, 4);
        }
        return null;
    }

    Texture2D TryGetIconForEntry(CharacterDatabase.BundleEntry entry, out string id)
    {
        id = ExtractIconIdFromEntry(entry);
        if (string.IsNullOrEmpty(id)) return null;

        List<IconEntry> icons = null;
        if (_dressIconMap.TryGetValue(id, out icons) && icons.Count > 0)
        {
            var iconEntry = icons[0];
            if (_iconCache.TryGetValue(iconEntry.file + "|" + iconEntry.name, out var cached) && cached != null)
                return cached;
            return GetOrQueueIconTexture(iconEntry);
        }
        return null;
    }

    Texture2D TryGetPartIcon(CharacterDatabase.BundleEntry entry, string title, out string id)
    {
        id = ExtractPartDisplayId(entry, title);
        if (string.IsNullOrEmpty(id))
            return null;

        // Hair thumbnails come from product_icon_25 sprites mapped via the
        // hairstyle master map (prism_hairstyle_master_map.tsv).
        if (string.Equals(title, "Hair", System.StringComparison.OrdinalIgnoreCase))
        {
            if (!TryFindHairstyleIcon(entry, out var hairIcon))
                return null;
            if (_iconCache.TryGetValue(hairIcon.file + "|" + hairIcon.name, out var cached) && cached != null)
                return cached;
            return GetOrQueueIconTexture(hairIcon);
        }

        // Face prefabs do not have reliable thumbnails in the product icon map.
        // Keep the grid/list readable with the ID placeholder instead of showing a
        // wrong dress/card icon.
        if (!string.Equals(title, "Body", System.StringComparison.OrdinalIgnoreCase))
            return null;

        // Body thumbnails must come from a real game/master preview mapping.
        // Dress color textures look plausible in the grid, but they are material
        // maps, not costume thumbnails, and caused wrong-looking preview cards.
        if (!TryFindVerifiedMasterIcon(entry, out var icon))
            return null;

        if (_iconCache.TryGetValue(icon.file + "|" + icon.name, out var cached2) && cached2 != null)
            return cached2;
        return GetOrQueueIconTexture(icon);
    }

    bool TryFindHairstyleIcon(CharacterDatabase.BundleEntry entry, out IconEntry icon)
    {
        icon = default;
        if (entry == null)
            return false;

        EnsureHairstyleMasterMapLoaded();
        if (_hairstyleMasterByPrefab.Count == 0)
            return false;

        if (entry.containers == null)
            return false;

        foreach (var container in entry.containers)
        {
            if (string.IsNullOrEmpty(container)) continue;
            var prefabName = Path.GetFileName(container);
            if (!_hairstyleMasterByPrefab.TryGetValue(prefabName, out var master))
                continue;

            if (string.IsNullOrEmpty(master.iconName) || string.IsNullOrEmpty(master.iconBundle))
                continue;

            icon = new IconEntry { name = master.iconName, file = master.iconBundle };
            return true;
        }

        return false;
    }

    bool TryFindVerifiedMasterIcon(CharacterDatabase.BundleEntry entry, out IconEntry icon)
    {
        icon = default;
        if (entry == null)
            return false;

        EnsureCostumeMasterMapLoaded();
        if (_costumeMasterByPrefab.Count == 0)
            return false;

        var selectedCharacterNumber = int.TryParse(_selectedChar, out var n) ? n : -1;
        if (entry.containers == null)
            return false;

        foreach (var container in entry.containers)
        {
            if (string.IsNullOrEmpty(container)) continue;
            var prefabName = Path.GetFileName(container);
            if (!_costumeMasterByPrefab.TryGetValue(prefabName, out var masters) || masters == null || masters.Count == 0)
                continue;

            var master = SelectCostumeMaster(masters, selectedCharacterNumber);
            if (master == null ||
                !string.Equals(master.source, "game_master", System.StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(master.iconName) ||
                string.IsNullOrEmpty(master.iconBundle))
                continue;

            icon = new IconEntry { name = master.iconName, file = master.iconBundle };
            return true;
        }

        return false;
    }

    static string ExtractPartDisplayId(CharacterDatabase.BundleEntry entry, string title)
    {
        if (string.Equals(title, "Body", System.StringComparison.OrdinalIgnoreCase))
        {
            var dressId = ExtractDressId(entry);
            if (!string.IsNullOrEmpty(dressId))
                return dressId.PadLeft(4, '0');
        }

        return ExtractIconIdFromEntry(entry);
    }

    bool TryFindStrictDressIcon(string selectedChar, string dressId, out IconEntry icon)
    {
        icon = default;
        if (string.IsNullOrEmpty(selectedChar) || string.IsNullOrEmpty(dressId))
            return false;

        var charId = NormalizeTwoDigitId(selectedChar);
        if (!_productIconMapByCharacter.TryGetValue(charId, out var icons) || icons == null || icons.Count == 0)
            return false;

        var normalizedDress = TrimLeadingZeros(dressId);
        var paddedDress = normalizedDress.PadLeft(4, '0');

        foreach (var candidate in icons)
        {
            if (!TryParseProductIconDigits(candidate.name, out var digits))
                continue;
            if (!digits.StartsWith(charId, System.StringComparison.Ordinal))
                continue;

            var tail = digits.Substring(charId.Length);
            var fourDigitCostume = tail.Length >= 4 ? tail.Substring(0, 4) : tail;
            var threeDigitCostume = tail.Length >= 3 ? tail.Substring(0, 3) : tail;
            var exactInlineKey = $"{charId}{paddedDress}";

            if (TrimLeadingZeros(fourDigitCostume) == normalizedDress ||
                TrimLeadingZeros(threeDigitCostume) == normalizedDress ||
                candidate.name.IndexOf(exactInlineKey, System.StringComparison.OrdinalIgnoreCase) >= 0)
            {
                icon = candidate;
                return true;
            }
        }

        return false;
    }

    bool TryFindPreviewIconForBodyEntry(CharacterDatabase.BundleEntry entry, out IconEntry icon)
    {
        icon = default;
        if (entry == null)
            return false;

        if (_bodyPreviewLinks == null || _bodyPreviewLinks.Count == 0)
            return false;

        foreach (var link in _bodyPreviewLinks)
        {
            if (link?.candidate == null)
                continue;

            if (!string.IsNullOrEmpty(entry.BundleName) &&
                string.Equals(link.candidate.prefabBundle, entry.BundleName, System.StringComparison.OrdinalIgnoreCase))
            {
                icon = link.icon;
                return true;
            }

            if (entry.containers == null || string.IsNullOrEmpty(link.candidate.prefab))
                continue;

            var prefab = Path.GetFileName(link.candidate.prefab);
            foreach (var container in entry.containers)
            {
                if (string.Equals(Path.GetFileName(container), prefab, System.StringComparison.OrdinalIgnoreCase))
                {
                    icon = link.icon;
                    return true;
                }
            }
        }

        return false;
    }

    bool TryFindDressTextureIcon(CharacterDatabase.BundleEntry entry, out IconEntry icon)
    {
        icon = default;
        EnsureDressColorTextureIndexLoaded();
        if (entry == null || _dressColorTextureIndex.Count == 0)
            return false;

        if (!TryParseDressPrefab(entry, out var dressId, out var code))
            return false;

        var upperCode = code.ToUpperInvariant();
        var candidates = new[]
        {
            $"Dress_{dressId}_{upperCode}_00_col",
            $"Dress_{dressId}_{upperCode}_00_col_01",
            $"Dress_{dressId}_{upperCode}_00_col_02",
            $"Dress_{dressId}_{upperCode}_00_col_03",
            $"Dress_{dressId}_{upperCode}_00_col_04",
            $"M_{dressId}_{upperCode}_skin_00"
        };

        foreach (var candidate in candidates)
        {
            if (_dressColorTextureIndex.TryGetValue(candidate, out icon))
                return true;
        }

        var prefix = $"Dress_{dressId}_{upperCode}_00_col";
        foreach (var pair in _dressColorTextureIndex)
        {
            if (pair.Key.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase) &&
                IsLikelyDressColorTexture(pair.Key))
            {
                icon = pair.Value;
                return true;
            }
        }

        return false;
    }

    static bool IsLikelyDressColorTexture(string textureName)
    {
        if (string.IsNullOrEmpty(textureName))
            return false;

        // Keep UI thumbnails on base color textures.  Mask/emission/bss textures
        // can be black or greyscale and were the source of black preview cards.
        return textureName.IndexOf("_Rmask", System.StringComparison.OrdinalIgnoreCase) < 0 &&
               textureName.IndexOf("_Smask", System.StringComparison.OrdinalIgnoreCase) < 0 &&
               textureName.IndexOf("_Emask", System.StringComparison.OrdinalIgnoreCase) < 0 &&
               textureName.IndexOf("_Nmask", System.StringComparison.OrdinalIgnoreCase) < 0 &&
               textureName.IndexOf("_bss", System.StringComparison.OrdinalIgnoreCase) < 0 &&
               textureName.IndexOf("_ilm", System.StringComparison.OrdinalIgnoreCase) < 0;
    }

    static bool TryParseDressPrefab(CharacterDatabase.BundleEntry entry, out string dressId, out string code)
    {
        dressId = null;
        code = null;
        if (entry == null) return false;

        static bool TryOne(string value, out string parsedDressId, out string parsedCode)
        {
            parsedDressId = null;
            parsedCode = null;
            if (string.IsNullOrEmpty(value)) return false;
            var m = Regex.Match(value, @"m_dress_(\d{4})_([a-z0-9]+)_00\.prefab", RegexOptions.IgnoreCase);
            if (!m.Success) return false;
            parsedDressId = m.Groups[1].Value;
            parsedCode = m.Groups[2].Value;
            return true;
        }

        if (entry.containers != null)
        {
            foreach (var container in entry.containers)
                if (TryOne(container, out dressId, out code)) return true;
        }

        if (entry.assets != null)
        {
            foreach (var asset in entry.assets)
                if (TryOne(asset?.name, out dressId, out code)) return true;
        }

        return TryOne(entry.file, out dressId, out code);
    }

    void BuildBodyPreviewLinks()
    {
        _bodyPreviewLinks.Clear();
        EnsureCostumeMasterMapLoaded();
        if (_costumeMasterByPrefab.Count == 0 || string.IsNullOrEmpty(_selectedChar))
            return;

        var selectedCharacterNumber = int.TryParse(_selectedChar, out var n) ? n : -1;
        var seen = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < _bodies.Count; i++)
        {
            var entry = _bodies[i];
            if (entry == null) continue;

            string matchedPrefab = null;
            CostumeMasterEntry matchedMaster = null;
            if (entry.containers != null)
            {
                foreach (var container in entry.containers)
                {
                    if (string.IsNullOrEmpty(container)) continue;
                    var file = Path.GetFileName(container);
                    if (!_costumeMasterByPrefab.TryGetValue(file, out var masters) || masters == null || masters.Count == 0)
                        continue;

                    var master = SelectCostumeMaster(masters, selectedCharacterNumber);
                    if (master == null)
                        continue;

                    matchedPrefab = file;
                    matchedMaster = master;
                    break;
                }
            }
            if (string.IsNullOrEmpty(matchedPrefab) || matchedMaster == null || !seen.Add(matchedPrefab + "|" + matchedMaster.costumeId))
                continue;

            var candidate = new PreviewPrefabCandidate
            {
                iconName = matchedMaster.iconName ?? "",
                iconBundle = matchedMaster.iconBundle ?? "",
                prefab = matchedMaster.prefabName,
                prefabBundle = entry.BundleName,
                score = 1000
            };

            IconEntry icon = default;
            if (string.Equals(matchedMaster.source, "game_master", System.StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(matchedMaster.iconName) &&
                !string.IsNullOrEmpty(matchedMaster.iconBundle))
                icon = new IconEntry { name = matchedMaster.iconName, file = matchedMaster.iconBundle };

            _bodyPreviewLinks.Add(new BodyPreviewLink
            {
                icon = icon,
                candidate = candidate,
                master = matchedMaster,
                bodyIndex = i
            });
        }
    }

    static CostumeMasterEntry SelectCostumeMaster(List<CostumeMasterEntry> masters, int selectedCharacterNumber)
    {
        if (masters == null || masters.Count == 0)
            return null;

        if (selectedCharacterNumber >= 0)
        {
            var exact = masters.FirstOrDefault(master =>
                int.TryParse(master.characterId, out var masterCharacterId) &&
                masterCharacterId == selectedCharacterNumber);
            if (exact != null)
                return exact;
        }

        return masters.FirstOrDefault(master => string.IsNullOrEmpty(master.characterId)) ?? masters[0];
    }

    static bool TryParseProductIconDigits(string iconName, out string digits)
    {
        digits = null;
        if (string.IsNullOrEmpty(iconName))
            return false;

        var match = Regex.Match(iconName, @"(?:product_)?icon_(?:10|24)_(\d{7})", RegexOptions.IgnoreCase);
        if (!match.Success)
            return false;

        digits = match.Groups[1].Value;
        return true;
    }

    static string NormalizeTwoDigitId(string id)
    {
        if (string.IsNullOrEmpty(id))
            return id;
        return int.TryParse(id, out var n) ? n.ToString("00") : id.PadLeft(2, '0');
    }

    static bool MatchesResourceSearch(CharacterDatabase.BundleEntry entry, string search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;

        var needle = search.Trim();
        if (entry == null)
            return false;

        if (!string.IsNullOrEmpty(entry.BundleName) &&
            entry.BundleName.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        if (!string.IsNullOrEmpty(entry.file) &&
            entry.file.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        if (!string.IsNullOrEmpty(ExtractIconIdFromEntry(entry)) &&
            ExtractIconIdFromEntry(entry).IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0)
            return true;

        if (entry.containers != null &&
            entry.containers.Any(value => !string.IsNullOrEmpty(value) &&
                value.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0))
            return true;

        return entry.assets != null &&
               entry.assets.Any(asset => asset != null && !string.IsNullOrEmpty(asset.name) &&
                   asset.name.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0);
    }

    // 鈹€鈹€鈹€ Generic part row renderer (Face, Hair, Body) 鈹€鈹€鈹€

    int DrawPartList(List<CharacterDatabase.BundleEntry> entries, int selected, ref Vector2 scrollPos, ref string search, string title, float height, bool visible, System.Action<bool> onVisibleChanged, System.Action<int> onSelect)
    {
        GUILayout.BeginHorizontal();
        var nextVisible = GUILayout.Toggle(visible, GUIContent.none, _toggleStyle, GUILayout.Width(24));
        if (nextVisible != visible)
            onVisibleChanged(nextVisible);
        GUILayout.Label($"{title} ({entries.Count})", _lblStyle, GUILayout.MinWidth(110));
        GUILayout.FlexibleSpace();
        _partViewMode = GUILayout.Toolbar(_partViewMode, PartViewTabs, _segmentStyle, GUILayout.Width(120), GUILayout.Height(26));
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Search", _smallStyle, GUILayout.Width(48));
        search = GUILayout.TextField(search ?? "", _searchStyle, GUILayout.Height(24));
        if (!string.IsNullOrEmpty(search) && GUILayout.Button("X", _btnStyle, GUILayout.Width(28), GUILayout.Height(24)))
            search = "";
        GUILayout.EndHorizontal();
        GUILayout.Space(3);

        var searchText = search;
        var filtered = entries
            .Select((entry, index) => new { entry, index })
            .Where(item => MatchesResourceSearch(item.entry, searchText))
            .ToList();
        GUILayout.Label($"Showing {filtered.Count}/{entries.Count}", _smallStyle);

        var wasEnabled = GUI.enabled;
        GUI.enabled = wasEnabled && visible;
        scrollPos = GUILayout.BeginScrollView(scrollPos, GUILayout.Height(Mathf.Max(80f, height - 58f)));
        if (_partViewMode == 0)
        {
            const int columns = 4;
            const float cardWidth = 92f;
            const float iconSize = 64f;
            for (var i = 0; i < filtered.Count; i++)
            {
                if (i % columns == 0)
                    GUILayout.BeginHorizontal();

                var item = filtered[i];
                var entry = item.entry;
                var icon = TryGetPartIcon(entry, title, out var id);
                var selectedCard = item.index == selected;
                GUILayout.BeginVertical(selectedCard ? _boxStyle : GUIStyle.none, GUILayout.Width(cardWidth));
                if (icon != null)
                {
                    if (GUILayout.Button(icon, GUILayout.Width(iconSize), GUILayout.Height(iconSize)))
                    { selected = item.index; onSelect(item.index); }
                }
                else if (GUILayout.Button(id ?? "??", selectedCard ? _boxStyle : _btnStyle, GUILayout.Width(iconSize), GUILayout.Height(iconSize)))
                { selected = item.index; onSelect(item.index); }

                GUILayout.Label(GetCompactResourceName(entry, 16, title), _smallStyle, GUILayout.Width(cardWidth), GUILayout.Height(34));
                GUILayout.EndVertical();

                if (i % columns == columns - 1 || i == filtered.Count - 1)
                    GUILayout.EndHorizontal();
            }
        }
        else
        {
            foreach (var item in filtered)
            {
                var entry = item.entry;
                var icon = TryGetPartIcon(entry, title, out var id);
                GUILayout.BeginHorizontal();
                if (icon != null)
                {
                    if (GUILayout.Button(icon, GUILayout.Width(56), GUILayout.Height(56)))
                    { selected = item.index; onSelect(item.index); }
                }
                else
                {
                    var fallback = id ?? "??";
                    var style = item.index == selected ? _boxStyle : _btnStyle;
                    if (GUILayout.Button(fallback, style, GUILayout.Width(56), GUILayout.Height(56)))
                    { selected = item.index; onSelect(item.index); }
                }

                var label = GetResourceRowLabel(entry, id);
                var textStyle = item.index == selected ? _boxStyle : _lblStyle;
                GUILayout.Label(label, textStyle, GUILayout.Height(56));
                GUILayout.EndHorizontal();
            }
        }
        GUILayout.EndScrollView();
        GUI.enabled = wasEnabled;
        return selected;
    }

    void SelectBodyIndex(int index)
    {
        if (index < 0 || index >= _bodies.Count)
            return;

        CancelDefaultPartLoad();
        _bodyVisible = true;
        var loader = CharacterLoader.Instance;
        if (loader == null)
        {
            Debug.LogError("[UI] CharacterLoader.Instance is null (Awake likely failed). Cannot load body.");
            return;
        }
        StartManualPartLoad(LoadBodyManualAsync(index));
    }

    void DrawBodyPreviewList(float height, float width)
    {
        BuildBodyPreviewLinks();

        GUILayout.BeginHorizontal();
        var nextVisible = GUILayout.Toggle(_bodyVisible, GUIContent.none, _toggleStyle, GUILayout.Width(24));
        if (nextVisible != _bodyVisible)
        {
            _bodyVisible = nextVisible;
            if (CharacterLoader.Instance != null) CharacterLoader.Instance.BodyVisible = nextVisible;
        }
        GUILayout.Label($"Body previews ({_bodyPreviewLinks.Count})", _lblStyle, GUILayout.MinWidth(150));
        if (GUILayout.Button("Reload master", _btnStyle, GUILayout.Width(108), GUILayout.Height(24)))
        {
            _costumeMasterMapLoaded = false;
            _costumeMasterByPrefab.Clear();
            BuildBodyPreviewLinks();
        }
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Search", _smallStyle, GUILayout.Width(48));
        _bodySearch = GUILayout.TextField(_bodySearch ?? "", _searchStyle, GUILayout.Height(24));
        if (!string.IsNullOrEmpty(_bodySearch) && GUILayout.Button("X", _btnStyle, GUILayout.Width(28), GUILayout.Height(24)))
            _bodySearch = "";
        GUILayout.EndHorizontal();

        var filtered = _bodyPreviewLinks
            .Where(link => BodyPreviewMatchesSearch(link, _bodySearch))
            .ToList();
        GUILayout.Label($"Showing {filtered.Count}/{_bodyPreviewLinks.Count}", _smallStyle);

        var wasEnabled = GUI.enabled;
        GUI.enabled = wasEnabled && _bodyVisible;
        _bodyScroll = GUILayout.BeginScrollView(_bodyScroll, GUILayout.Height(Mathf.Max(80f, height - 58f)));
        const float cardWidth = 104f;
        const float iconSize = 72f;
        var columns = Mathf.Clamp(Mathf.FloorToInt((width - 18f) / (cardWidth + 5f)), 1, 5);
        for (var i = 0; i < filtered.Count; i++)
        {
            if (i % columns == 0)
                GUILayout.BeginHorizontal();

            var link = filtered[i];
            var selectedCard = link.bodyIndex == _selectedBody;
            var icon = GetOrQueueIconTexture(link.icon);
            GUILayout.BeginVertical(selectedCard ? _boxStyle : GUIStyle.none, GUILayout.Width(cardWidth));
            if (icon != null)
            {
                if (GUILayout.Button(icon, GUILayout.Width(iconSize), GUILayout.Height(iconSize)))
                    SelectBodyIndex(link.bodyIndex);
            }
            else
            {
                var fallback = !string.IsNullOrEmpty(link.master?.costumeId) ? link.master.costumeId : "preview";
                if (GUILayout.Button(fallback, selectedCard ? _boxStyle : _btnStyle, GUILayout.Width(iconSize), GUILayout.Height(iconSize)))
                    SelectBodyIndex(link.bodyIndex);
            }

            GUILayout.Label(GetBodyPreviewCardLabel(link), _smallStyle, GUILayout.Width(cardWidth), GUILayout.Height(54));
            GUILayout.EndVertical();

            if (i % columns == columns - 1 || i == filtered.Count - 1)
                GUILayout.EndHorizontal();
        }
        GUILayout.EndScrollView();
        GUI.enabled = wasEnabled;

        if (_bodyPreviewLinks.Count == 0)
            GUILayout.Label("No true costume master map. Need game MasterData dump: PrismData/prism_costume_master_map.tsv", _smallStyle);
    }

    void DrawExpressionControls(float height)
    {
        if (IsCharacterLoadPending)
        {
            GUILayout.Label("正在绑定角色表情…", _lblStyle);
            return;
        }
        var loader = CharacterLoader.Instance;
        var face = loader?.CurrentFacialController;
        if (face == null || !face.IsReady)
        {
            GUILayout.Label("当前角色的表情控制器未就绪。", _lblStyle);
            return;
        }

        _expressionScroll = GUILayout.BeginScrollView(_expressionScroll, GUILayout.Height(Mathf.Max(80f, height)));
        if (face.IsAnimationOwned)
            GUILayout.Label("播放中的动画可能正在控制部分表情。", _smallStyle);
        GUILayout.BeginHorizontal();
        face.AutoBlink = GUILayout.Toggle(face.AutoBlink, "自动眨眼", _toggleStyle, GUILayout.Width(100), GUILayout.Height(25));
        if (GUILayout.Button("眨眼", _btnStyle, GUILayout.Height(25)))
            face.BlinkNow();
        if (GUILayout.Button("重置表情", _btnStyle, GUILayout.Height(25)))
            face.ResetExpression();
        GUILayout.EndHorizontal();

        GUILayout.Space(6);
        GUILayout.Label("表情预设", _smallStyle);
        GUILayout.BeginHorizontal();
        DrawExpressionPresetButton(face, "平静", "normal");
        DrawExpressionPresetButton(face, "微笑", "smile");
        DrawExpressionPresetButton(face, "严肃", "serious");
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        DrawExpressionPresetButton(face, "难过", "sad");
        DrawExpressionPresetButton(face, "生气", "angry");
        DrawExpressionPresetButton(face, "惊讶", "surprise");
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        DrawExpressionPresetButton(face, "害羞", "shy");
        DrawExpressionPresetButton(face, "特殊", "unique");
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();

        GUILayout.Space(6);
        GUILayout.Label("眼睛", _smallStyle);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("睁眼", _btnStyle, GUILayout.Height(25))) face.SetEyes(0f, 0f);
        if (GUILayout.Button("闭眼", _btnStyle, GUILayout.Height(25))) face.SetEyes(1f, 1f);
        if (GUILayout.Button("左眼眨", _btnStyle, GUILayout.Height(25))) face.SetEyes(1f, 0f);
        if (GUILayout.Button("右眼眨", _btnStyle, GUILayout.Height(25))) face.SetEyes(0f, 1f);
        if (GUILayout.Button("笑眼", _btnStyle, GUILayout.Height(25))) face.SetEyes(0f, 0f, 1f, 1f);
        GUILayout.EndHorizontal();

        GUILayout.Space(6);
        GUILayout.Label("口型", _smallStyle);
        GUILayout.BeginHorizontal();
        DrawMouthButton(face, "A", "Mouth_A");
        DrawMouthButton(face, "I", "Mouth_I");
        DrawMouthButton(face, "U", "Mouth_U");
        DrawMouthButton(face, "E", "Mouth_E");
        DrawMouthButton(face, "O", "Mouth_O");
        if (GUILayout.Button("复位", _btnStyle, GUILayout.Height(25))) face.SetMouth(null);
        GUILayout.EndHorizontal();

        GUILayout.Space(4);
        GUILayout.Label("视线", _smallStyle);
        var gazeX = DrawExpressionValueSlider("水平", face.GazeX, -1f, 1f);
        var gazeY = DrawExpressionValueSlider("垂直", face.GazeY, -1f, 1f);
        if (!Mathf.Approximately(gazeX, face.GazeX) || !Mathf.Approximately(gazeY, face.GazeY))
            face.SetGaze(gazeX, gazeY);
        if (GUILayout.Button("视线居中", _btnStyle, GUILayout.Height(24)))
            face.SetGaze(0f, 0f);

        GUILayout.Space(6);
        GUILayout.Label("表情参数", _smallStyle);
        foreach (var parameter in PrismFacialController.StandardParameters)
        {
            var current = face.GetParameter(parameter);
            var next = DrawExpressionValueSlider(parameter, current, 0f, 1f);
            if (!Mathf.Approximately(current, next))
                face.SetParameter(parameter, next);
        }
        GUILayout.EndScrollView();
    }

    void DrawExpressionPresetButton(PrismFacialController face, string label, string preset)
    {
        if (GUILayout.Button(label, _btnStyle, GUILayout.Height(25)))
            face.SetPreset(preset);
    }

    void DrawMouthButton(PrismFacialController face, string label, string parameter)
    {
        if (GUILayout.Button(label, _btnStyle, GUILayout.Height(25)))
            face.SetMouth(parameter);
    }

    float DrawExpressionValueSlider(string label, float value, float min, float max)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, _smallStyle, GUILayout.Width(120));
        var next = GUILayout.HorizontalSlider(value, min, max, GUILayout.MinWidth(120), GUILayout.Height(20));
        GUILayout.Label(next.ToString("0.00"), _smallStyle, GUILayout.Width(38));
        GUILayout.EndHorizontal();
        return next;
    }

    static bool BodyPreviewMatchesSearch(BodyPreviewLink link, string search)
    {
        if (link == null) return false;
        if (string.IsNullOrWhiteSpace(search)) return true;
        var needle = search.Trim();
        return (!string.IsNullOrEmpty(link.icon.name) && link.icon.name.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0) ||
               (!string.IsNullOrEmpty(link.icon.file) && link.icon.file.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0) ||
               (!string.IsNullOrEmpty(link.candidate?.prefab) && link.candidate.prefab.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0) ||
               (!string.IsNullOrEmpty(link.candidate?.prefabBundle) && link.candidate.prefabBundle.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0) ||
               (!string.IsNullOrEmpty(link.master?.costumeId) && link.master.costumeId.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0) ||
               (!string.IsNullOrEmpty(link.master?.resourceId) && link.master.resourceId.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0);
    }

    static string GetBodyPreviewCardLabel(BodyPreviewLink link)
    {
        var digits = !string.IsNullOrEmpty(link.master?.costumeId) ? $"costume {link.master.costumeId}" : "costume ?";
        var prefab = Path.GetFileNameWithoutExtension(link.candidate?.prefab ?? "");
        if (prefab.StartsWith("m_dress_", System.StringComparison.OrdinalIgnoreCase))
            prefab = prefab.Substring("m_dress_".Length);
        if (prefab.Length > 18)
            prefab = prefab.Substring(0, 17) + "…";
        var res = !string.IsNullOrEmpty(link.master?.resourceId) ? $"res {link.master.resourceId}" : "";
        return $"{digits}\n{prefab}\n{res}";
    }

    void DrawAccessoryList(List<CharacterDatabase.BundleEntry> entries, HashSet<int> selected, ref Vector2 scrollPos, float height, bool visible, System.Action<bool> onVisibleChanged, System.Action<int, bool> onToggle)
    {
        DrawItemThumbnailAccessories(entries, selected, ref scrollPos, height, visible, onVisibleChanged, onToggle);
    }
    Dictionary<string, List<IconEntry>> ParseIconJson(string jsonText)
    {
        var result = new Dictionary<string, List<IconEntry>>();
        var entryPattern = new Regex("\"name\"\\s*:\\s*\"([^\"]+)\"\\s*,\\s*\"file\"\\s*:\\s*\"([^\"]+)\"", RegexOptions.Compiled);
        var charIdPattern = new Regex(@"(?:product_)?icon_(?:10|24)_\d{4}(\d{3})", RegexOptions.IgnoreCase);

        foreach (Match m in entryPattern.Matches(jsonText))
        {
            var name = m.Groups[1].Value;
            var file = m.Groups[2].Value;

            var charMatch = charIdPattern.Match(name);
            if (!charMatch.Success) continue;

            var charId = NormalizeTwoDigitId(charMatch.Groups[1].Value);
            if (!result.ContainsKey(charId))
                result[charId] = new List<IconEntry>();
            result[charId].Add(new IconEntry { name = name, file = file });
        }
        return result;
    }

    Texture2D GetOrQueueIconTexture(IconEntry icon)
    {
        if (string.IsNullOrEmpty(icon.file) || string.IsNullOrEmpty(icon.name))
            return null;
        var key = icon.file + "|" + icon.name;
        if (_iconCache.TryGetValue(key, out var cached) && cached != null)
            return cached;
        if (!_iconFailed.Contains(key) && _iconPending.Add(key))
            _iconQueue.Enqueue(icon);
        return null;
    }

    IEnumerator PumpIconQueue()
    {
        while (_iconQueue.Count > 0)
        {
            // Character parts and cloth take priority over thumbnails. The old
            // IMGUI path synchronously opened every icon bundle while loading a
            // character, causing long freezes on costumes with many previews.
            var loader = CharacterLoader.Instance;
            if (_defaultPartLoader != null || _manualPartLoader != null ||
                (loader != null && loader.IsSpringPhysicsRefreshPending))
            {
                yield return null;
                continue;
            }

            var icon = _iconQueue.Dequeue();
            var key = icon.file + "|" + icon.name;
            Texture2D texture = null;
            yield return LoadIconTextureAsync(icon, value => texture = value);
            _iconPending.Remove(key);
            if (texture != null)
                _iconCache[key] = texture;
            else
                _iconFailed.Add(key);
            // Bound the icon work to one card per frame, even when the bundle
            // and texture requests complete immediately from Unity's cache.
            yield return null;
        }
        _iconPump = null;
    }

    IEnumerator LoadIconTextureAsync(IconEntry icon, System.Action<Texture2D> onDone)
    {
        AssetBundle ab = null;
        if (BundleManager.Instance != null)
            yield return BundleManager.Instance.LoadOnlyAsync(icon.file, value => ab = value);
        if (ab == null)
        {
            onDone(null);
            yield break;
        }

        var wanted = NormalizeTextureLookupName(icon.name);
        // Accessory products also have 8/9 digit IDs. Never accept a prefix of
        // an ID: that can silently load a different accessory from an atlas.
        var idMatch = Regex.Match(icon.name, @"^(?:product_)?icon_(10|24|25|26)_(\d{7,})(?:_NoFrame)?(?:\.png)?$", RegexOptions.IgnoreCase);
        var alternate = idMatch.Success
            ? NormalizeTextureLookupName("product_icon_" + idMatch.Groups[1].Value + "_" + idMatch.Groups[2].Value)
            : wanted;

        var spritesRequest = ab.LoadAllAssetsAsync<Sprite>();
        while (!spritesRequest.isDone)
            yield return null;
        foreach (var asset in spritesRequest.allAssets)
        {
            var sprite = asset as Sprite;
            if (sprite == null || sprite.texture == null)
                continue;
            var name = NormalizeTextureLookupName(sprite.name);
            if (name != wanted && name != alternate && name != alternate + "noframe")
                continue;
            var cropped = CreateIconTexture(sprite);
            if (cropped != null)
            {
                onDone(cropped);
                yield break;
            }
        }

        var texturesRequest = ab.LoadAllAssetsAsync<Texture2D>();
        while (!texturesRequest.isDone)
            yield return null;
        foreach (var asset in texturesRequest.allAssets)
        {
            var texture = asset as Texture2D;
            if (texture == null)
                continue;
            var name = NormalizeTextureLookupName(texture.name);
            if (name == wanted || name == alternate || name == alternate + "noframe")
            {
                onDone(texture);
                yield break;
            }
        }
        // A missing exact sprite/texture is not permission to use the first
        // atlas or material map in this bundle.
        onDone(null);
    }

    Texture2D LoadIconTexture(IconEntry icon)
    {
        if (string.IsNullOrEmpty(icon.file) || string.IsNullOrEmpty(icon.name))
            return null;

        var cacheKey = icon.file + "|" + icon.name;
        if (_iconCache.TryGetValue(cacheKey, out var cached))
        {
            if (cached != null) return cached;
            else _iconCache.Remove(cacheKey);
        }

        var ab = BundleManager.Instance != null ? BundleManager.Instance.LoadOnly(icon.file) : null;
        if (ab == null) return null;

        var idMatch = Regex.Match(icon.name, @"^(?:product_)?icon_(10|24|25|26)_(\d{7,})(?:_NoFrame)?(?:\.png)?$", RegexOptions.IgnoreCase);
        string[] candidates;
        if (idMatch.Success)
        {
            var productType = idMatch.Groups[1].Value;
            var id = idMatch.Groups[2].Value;
            candidates = new[]
            {
                $"product_icon_{productType}_{id}",
                $"product_icon_{productType}_{id}.png",
                $"icon_{productType}_{id}",
                $"icon_{productType}_{id}.png",
                $"product_icon_{productType}_{id}_NoFrame",
                $"product_icon_{productType}_{id}_NoFrame.png",
                $"icon_{productType}_{id}_NoFrame",
                $"icon_{productType}_{id}_NoFrame.png",
                icon.name,
                icon.name + ".png",
                icon.name.ToLower(),
                icon.name.ToLower() + ".png"
            };
        }
        else
        {
            candidates = new[] { icon.name, icon.name + ".png", icon.name.ToLower(), icon.name.ToLower() + ".png" };
        }

        // Product icons are authored as Sprite sub-assets. Loading the
        // Texture2D first can return the whole atlas instead of the cropped
        // hairstyle icon, which made hair thumbnails show the wrong image.
        Texture2D tex = null;
        foreach (var candidate in candidates)
        {
            var sprite = ab.LoadAsset<Sprite>(candidate);
            if (sprite == null || sprite.texture == null)
                continue;

            tex = CreateIconTexture(sprite);
            if (tex != null)
                break;
        }

        foreach (var candidate in candidates)
        {
            if (tex != null)
                break;
            tex = ab.LoadAsset<Texture2D>(candidate);
            if (tex != null) break;
        }

        if (tex == null)
        {
            var all = ab.LoadAllAssets<Texture2D>();
            var wanted = NormalizeTextureLookupName(icon.name);
            foreach (var candidate in all)
            {
                if (candidate == null)
                    continue;

                if (string.Equals(NormalizeTextureLookupName(candidate.name), wanted, System.StringComparison.OrdinalIgnoreCase))
                {
                    tex = candidate;
                    break;
                }
            }

        }

        if (tex != null)
            _iconCache[cacheKey] = tex;

        return tex;
    }

    static Texture2D CreateIconTexture(Sprite sprite)
    {
        if (sprite == null || sprite.texture == null)
            return null;

        var source = sprite.texture;
        var rect = sprite.textureRect;
        var width = Mathf.Max(1, Mathf.RoundToInt(rect.width));
        var height = Mathf.Max(1, Mathf.RoundToInt(rect.height));
        var fullTexture = rect.x <= 0.5f && rect.y <= 0.5f &&
                          Mathf.Abs(rect.width - source.width) <= 1f &&
                          Mathf.Abs(rect.height - source.height) <= 1f;
        if (fullTexture)
            return source;

        var cropped = new Texture2D(width, height, TextureFormat.RGBA32, false, false)
        {
            name = sprite.name + "_IconTexture"
        };
        var renderTarget = RenderTexture.GetTemporary(
            width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var previous = RenderTexture.active;
        try
        {
            var scale = new Vector2(rect.width / source.width, rect.height / source.height);
            var offset = new Vector2(rect.x / source.width, rect.y / source.height);
            Graphics.Blit(source, renderTarget, scale, offset);
            RenderTexture.active = renderTarget;
            cropped.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            cropped.Apply(false, false);
            return cropped;
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning($"[UI] Failed to crop sprite icon {sprite.name}: {ex.Message}");
            Destroy(cropped);
            return null;
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(renderTarget);
        }
    }

    static string NormalizeTextureLookupName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return "";

        return Path.GetFileNameWithoutExtension(name).Replace("_", "").Replace("-", "").ToLowerInvariant();
    }

    void InitStyles()
    {
        if (_stylesInit) return;
        _stylesInit = true;

        var text = WorkspaceInk;
        var muted = WorkspaceMuted;
        var surface = WardrobeTexture(new Color32(248, 248, 248, 255), WorkspaceLine, 1);
        var surfaceHover = WardrobeTexture(new Color32(230, 233, 237, 255), new Color32(158, 166, 177, 255), 1);
        var surfacePressed = WardrobeTexture(WorkspaceSelection, WorkspaceAccent, 1);
        var accent = WardrobeTexture(WorkspaceAccent, WorkspaceAccent, 1);
        var accentHover = WardrobeTexture(new Color32(61, 109, 158, 255), WorkspaceAccent, 1);
        var accentPressed = WardrobeTexture(new Color32(39, 75, 113, 255), WorkspaceAccent, 1);
        var panel = WardrobeTexture(WorkspaceSurface, WorkspaceLine, 0);
        var toolbar = WardrobeTexture(new Color32(224, 226, 228, 255), WorkspaceLine, 0);

        _btnStyle = new GUIStyle(GUI.skin.button)
        {
            fontSize = 14,
            alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(10, 10, 4, 4),
            border = new RectOffset(2, 2, 2, 2),
            clipping = TextClipping.Clip,
            margin = new RectOffset(0, 5, 0, 4)
        };
        _btnStyle.normal.background = surface;
        _btnStyle.normal.textColor = text;
        _btnStyle.hover.background = surfaceHover;
        _btnStyle.hover.textColor = text;
        _btnStyle.active.background = surfacePressed;
        _btnStyle.active.textColor = text;
        _btnStyle.focused.background = surfaceHover;
        _btnStyle.focused.textColor = text;
        _btnStyle.onNormal.background = accent;
        _btnStyle.onNormal.textColor = Color.white;
        _btnStyle.onHover.background = accentHover;
        _btnStyle.onHover.textColor = Color.white;
        _btnStyle.onActive.background = accentPressed;
        _btnStyle.onActive.textColor = Color.white;

        _primaryBtnStyle = new GUIStyle(_btnStyle)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold
        };
        _primaryBtnStyle.normal.background = accent;
        _primaryBtnStyle.hover.background = accentHover;
        _primaryBtnStyle.active.background = accentPressed;
        _primaryBtnStyle.normal.textColor = Color.white;
        _primaryBtnStyle.hover.textColor = Color.white;
        _primaryBtnStyle.active.textColor = Color.white;
        _primaryBtnStyle.focused.background = accentHover;
        _primaryBtnStyle.focused.textColor = Color.white;

        _segmentStyle = new GUIStyle(_btnStyle)
        {
            alignment = TextAnchor.MiddleCenter,
            padding = new RectOffset(8, 8, 3, 3),
            fontSize = 13
        };
        _segmentSelectedStyle = new GUIStyle(_segmentStyle) { fontStyle = FontStyle.Bold };
        _segmentSelectedStyle.normal.background = accent;
        _segmentSelectedStyle.hover.background = accentHover;
        _segmentSelectedStyle.active.background = accentPressed;
        _segmentSelectedStyle.normal.textColor = Color.white;
        _segmentSelectedStyle.hover.textColor = Color.white;
        _segmentSelectedStyle.active.textColor = Color.white;
        _segmentSelectedStyle.focused.background = accentHover;
        _segmentSelectedStyle.focused.textColor = Color.white;

        _lblStyle = new GUIStyle(GUI.skin.label) { fontSize = 14, normal = { textColor = text } };
        _boxStyle = new GUIStyle(_btnStyle)
        {
            fontStyle = FontStyle.Bold,
            normal = { background = surfacePressed, textColor = WorkspaceAccent }
        };
        _headerStyle = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, normal = { textColor = text } };
        _smallStyle = new GUIStyle(GUI.skin.label) { fontSize = 12, normal = { textColor = muted } };
        _panelStyle = new GUIStyle(GUI.skin.box)
        {
            padding = new RectOffset(10, 10, 10, 10),
            border = new RectOffset(2, 2, 2, 2),
            normal = { background = panel }
        };
        _toolbarStyle = new GUIStyle(GUI.skin.box)
        {
            padding = new RectOffset(10, 10, 6, 6),
            border = new RectOffset(2, 2, 2, 2),
            normal = { background = toolbar }
        };
        _searchStyle = new GUIStyle(GUI.skin.textField)
        {
            fontSize = 14,
            padding = new RectOffset(9, 9, 5, 5),
            border = new RectOffset(2, 2, 2, 2),
            normal = { background = surface, textColor = text },
            focused = { background = surfacePressed, textColor = text },
            hover = { background = surfaceHover, textColor = text }
        };
        _toggleStyle = new GUIStyle(GUI.skin.toggle)
        {
            fontSize = 13,
            normal = { textColor = text },
            onNormal = { textColor = WorkspaceAccent },
            hover = { textColor = WorkspaceAccent },
            onHover = { textColor = WorkspaceAccent }
        };
        _progressLabelStyle = new GUIStyle(_smallStyle)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
            normal = { textColor = Color.white }
        };
        _emptyStateStyle = new GUIStyle(_lblStyle)
        {
            alignment = TextAnchor.MiddleCenter,
            wordWrap = true,
            fontSize = 15
        };
        _toastStyle = new GUIStyle(_toolbarStyle)
        {
            padding = new RectOffset(14, 10, 8, 8)
        };
    }

    void DrawSectionHeader(string text)
    {
        GUILayout.Label(text, _headerStyle);
        var rect = GUILayoutUtility.GetLastRect();
        if (Event.current == null || Event.current.type != EventType.Repaint)
            return;

        DrawUiRect(new Rect(rect.x, rect.yMax - 2f, 30f, 2f), new Color(0.10f, 0.68f, 0.77f, 0.95f));
        DrawUiRect(new Rect(rect.x + 32f, rect.yMax - 2f, 7f, 2f), new Color(0.91f, 0.66f, 0.20f, 0.95f));
    }

    static void DrawGoldCornerMarks(Rect rect)
    {
        if (Event.current == null || Event.current.type != EventType.Repaint)
            return;

        const float mark = 8f;
        const float thickness = 2f;
        var color = new Color(1f, 0.78f, 0.29f, 1f);
        DrawUiRect(new Rect(rect.x + 2f, rect.y + 2f, mark, thickness), color);
        DrawUiRect(new Rect(rect.x + 2f, rect.y + 2f, thickness, mark), color);
        DrawUiRect(new Rect(rect.xMax - mark - 2f, rect.y + 2f, mark, thickness), color);
        DrawUiRect(new Rect(rect.xMax - thickness - 2f, rect.y + 2f, thickness, mark), color);
        DrawUiRect(new Rect(rect.x + 2f, rect.yMax - thickness - 2f, mark, thickness), color);
        DrawUiRect(new Rect(rect.x + 2f, rect.yMax - mark - 2f, thickness, mark), color);
        DrawUiRect(new Rect(rect.xMax - mark - 2f, rect.yMax - thickness - 2f, mark, thickness), color);
        DrawUiRect(new Rect(rect.xMax - thickness - 2f, rect.yMax - mark - 2f, thickness, mark), color);
    }

    static void DrawUiRect(Rect rect, Color color)
    {
        var oldColor = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = oldColor;
    }

    void OnGUI()
    {
        InitStyles();
        DrawGameWardrobeUI();
    }

    void DrawSettingsBar(float height)
    {
        var rect = new Rect(10, 4, Screen.width - 20, height);
        GUI.Box(rect, GUIContent.none, _toolbarStyle);
        GUILayout.BeginArea(new Rect(rect.x + 10, rect.y + 4, rect.width - 20, rect.height - 6));

        GUILayout.BeginHorizontal();
        if (GUILayout.Button(
                _settingsOpen ? "▼ 导出与显示设置" : "▶ 导出与显示设置",
                _btnStyle,
                GUILayout.Width(160),
                GUILayout.Height(24)))
            _settingsOpen = !_settingsOpen;

        var orbit = Camera.main != null ? Camera.main.GetComponent<OrbitCamera>() : Object.FindFirstObjectByType<OrbitCamera>();
        var camMode = orbit == null
            ? "相机未知"
            : orbit.CurrentMode == OrbitCamera.Mode.FreeFly ? "自由相机" : "环绕相机";
        GUILayout.Label($"{camMode}  ·  导出到 {FbxExporter.OutputFolder}", _smallStyle, GUILayout.Height(24));
        GUILayout.FlexibleSpace();
        GUILayout.Label(GetCompactExportStatus(), _smallStyle, GUILayout.Height(24));
        GUILayout.EndHorizontal();

        if (_settingsOpen)
        {
            GUILayout.Space(4);
            GUILayout.BeginHorizontal();
            GUILayout.Label("游戏资源", _smallStyle, GUILayout.Width(72), GUILayout.Height(22));
            GUILayout.Label(BundleManager.Instance != null ? BundleManager.Instance.EffectiveBundleRoot : "等待游戏资源初始化", _smallStyle, GUILayout.Height(22));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label("显示", _smallStyle, GUILayout.Width(72), GUILayout.Height(22));
            GUILayout.Label("游戏材质", _smallStyle, GUILayout.Width(78), GUILayout.Height(22));
            if (orbit != null)
            {
                var skybox = GUILayout.Toggle(orbit.SkyboxEnabled, "天空盒", _toggleStyle, GUILayout.Width(80), GUILayout.Height(22));
                if (skybox != orbit.SkyboxEnabled) orbit.SkyboxEnabled = skybox;
            }

            GUILayout.FlexibleSpace();
            if (orbit != null)
            {
                if (GUILayout.Button(
                        orbit.CurrentMode == OrbitCamera.Mode.FreeFly ? "切换到环绕" : "切换到自由相机",
                        _segmentStyle,
                        GUILayout.Width(120),
                        GUILayout.Height(22)))
                    orbit.ToggleMode();
                if (GUILayout.Button("重置相机", _segmentStyle, GUILayout.Width(84), GUILayout.Height(22)))
                    orbit.Reset();
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("导出位置", _smallStyle, GUILayout.Width(72), GUILayout.Height(22));
            var useDefault = GUILayout.Toggle(FbxExporter.UseDefaultOutputPath, "桌面默认目录", _toggleStyle, GUILayout.Width(116), GUILayout.Height(22));
            if (useDefault != FbxExporter.UseDefaultOutputPath)
                FbxExporter.UseDefaultOutputPath = useDefault;

            if (useDefault)
            {
                GUILayout.Label(FbxExporter.BuiltinDefaultOutputFolder, _smallStyle, GUILayout.Height(22));
            }
            else
            {
                var custom = GUILayout.TextField(FbxExporter.CustomOutputFolder ?? "", GUILayout.MinWidth(280), GUILayout.Height(22));
                if (custom != (FbxExporter.CustomOutputFolder ?? ""))
                    FbxExporter.CustomOutputFolder = custom;
#if UNITY_EDITOR
                if (GUILayout.Button("浏览…", _btnStyle, GUILayout.Width(60), GUILayout.Height(22)))
                {
                    var picked = UnityEditor.EditorUtility.OpenFolderPanel(
                        "选择 FBX 导出目录",
                        string.IsNullOrWhiteSpace(FbxExporter.CustomOutputFolder)
                            ? FbxExporter.BuiltinDefaultOutputFolder
                            : FbxExporter.CustomOutputFolder,
                        "");
                    if (!string.IsNullOrEmpty(picked))
                        FbxExporter.CustomOutputFolder = picked;
                }
#endif
            }
            if (GUILayout.Button("打开文件夹", _segmentStyle, GUILayout.Width(94), GUILayout.Height(22)))
                OpenExportFolder();
            GUILayout.EndHorizontal();

            DrawExportAnimationSetting();
            GUILayout.BeginHorizontal();
            GUILayout.Label("导出质量", _smallStyle, GUILayout.Width(72), GUILayout.Height(22));
            var preset = GetExportPreset();
            if (GUILayout.Button("快速", preset == 0 ? _segmentSelectedStyle : _segmentStyle, GUILayout.Width(66), GUILayout.Height(22)))
                ApplyExportPreset(0);
            if (GUILayout.Button("标准", preset == 1 ? _segmentSelectedStyle : _segmentStyle, GUILayout.Width(66), GUILayout.Height(22)))
                ApplyExportPreset(1);
            if (GUILayout.Button("高质量", preset == 2 ? _segmentSelectedStyle : _segmentStyle, GUILayout.Width(76), GUILayout.Height(22)))
                ApplyExportPreset(2);
            GUILayout.Label(
                preset == 0
                    ? $"前 {FbxExporter.QuickBakeSeconds:0} 秒 · 15fps · 适合测试"
                    : preset == 1
                        ? "完整动画 · 30fps · 推荐"
                        : "完整动画 · 60fps · 文件更大、耗时更长",
                _smallStyle,
                GUILayout.Height(22));
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            GUILayout.Label("物理动画", _smallStyle, GUILayout.Width(72), GUILayout.Height(22));
            var bakePhysics = GUILayout.Toggle(
                FbxExporter.BakePhysics,
                "烘焙头发、裙摆和配件",
                _toggleStyle,
                GUILayout.Width(190),
                GUILayout.Height(22));
            if (bakePhysics != FbxExporter.BakePhysics)
                FbxExporter.BakePhysics = bakePhysics;
            GUILayout.Label(
                bakePhysics
                    ? "已开启（推荐）：记录每一帧的物理骨骼姿态"
                    : "已关闭：导出结果中的头发和裙摆会是硬的",
                _smallStyle,
                GUILayout.Height(22));
            GUILayout.EndHorizontal();
        }

        GUILayout.EndArea();
    }

    void DrawExportAnimationSetting()
    {
        FbxExporter.IncludeAnimation = GUILayout.Toggle(FbxExporter.IncludeAnimation,
            "导出时包含当前动作", _toggleStyle, GUILayout.Height(25));
    }

    int GetExportPreset()
    {
        if (!FbxExporter.BakeFullAnimation) return 0;
        return FbxExporter.BakeFps >= 60 ? 2 : 1;
    }

    static void ApplyExportPreset(int preset)
    {
        FbxExporter.BakePhysics = true;
        if (preset <= 0)
        {
            FbxExporter.BakeFullAnimation = false;
            FbxExporter.BakeFps = 15;
        }
        else
        {
            FbxExporter.BakeFullAnimation = true;
            FbxExporter.BakeFps = preset >= 2 ? 60 : 30;
        }
    }

    string GetCompactExportStatus()
    {
        if (_exportBusy || FbxExporter.IsExportBusy)
        {
            var phase = string.IsNullOrEmpty(FbxExporter.ProgressPhase) ? "准备导出" : FbxExporter.ProgressPhase;
            return $"{phase}  {FbxExporter.Progress01 * 100f:0}%";
        }
        if (!string.IsNullOrEmpty(_toastMessage))
            return _toastMessage;
        if (!string.IsNullOrEmpty(_pendingCharacterId))
            return "准备加载角色…";
        if (_defaultPartLoader != null)
            return "正在加载角色，请稍候…";
        if (!string.IsNullOrEmpty(FbxExporter.LastOutputPath))
            return "上次导出：" + Path.GetFileName(FbxExporter.LastOutputPath);
        return "就绪";
    }

    static void OpenExportFolder()
    {
        try
        {
            var folder = FbxExporter.OutputFolder;
            if (!Directory.Exists(folder))
                Directory.CreateDirectory(folder);
            Application.OpenURL(folder);
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning("[UI] Open export folder failed: " + ex.Message);
        }
    }

    void DrawExportProgressBar(float y)
    {
        var pad = 10f;
        var rect = new Rect(pad, y, Screen.width - pad * 2f, 32f);
        GUI.Box(rect, GUIContent.none, _toolbarStyle);

        var p = Mathf.Clamp01(FbxExporter.Progress01);
        var barOuter = new Rect(rect.x + 8f, rect.y + 6f, rect.width - 16f, 20f);
        // Track
        GUI.color = new Color(0.72f, 0.82f, 0.85f, 0.98f);
        GUI.DrawTexture(barOuter, Texture2D.whiteTexture);
        // Fill
        var fillW = barOuter.width * p;
        GUI.color = new Color(0.10f, 0.64f, 0.75f, 1f);
        if (fillW > 0f)
            GUI.DrawTexture(new Rect(barOuter.x, barOuter.y, fillW, barOuter.height), Texture2D.whiteTexture);
        GUI.color = Color.white;

        var phase = string.IsNullOrEmpty(FbxExporter.ProgressPhase) ? "导出中" : FbxExporter.ProgressPhase;
        string detail;
        if (FbxExporter.ProgressTotal > 0)
        {
            detail = FbxExporter.ProgressEtaSeconds > 0.05f
                ? $"{phase}  {FbxExporter.ProgressCurrent}/{FbxExporter.ProgressTotal}  {p * 100f:0.0}%  ETA {FbxExporter.ProgressEtaSeconds:0.0}s"
                : $"{phase}  {FbxExporter.ProgressCurrent}/{FbxExporter.ProgressTotal}  {p * 100f:0.0}%";
        }
        else
        {
            detail = $"{phase}  {p * 100f:0.0}%";
        }

        GUI.Label(barOuter, detail, _progressLabelStyle);
    }

    void DrawTopToolbar(float height, float leftWidth, float rightWidth, float settingsHeight)
    {
        var y = 4f + settingsHeight + 2f;
        var rect = new Rect(10, y, Screen.width - 20, 46);
        GUI.Box(rect, GUIContent.none, _toolbarStyle);
        GUILayout.BeginArea(new Rect(rect.x + 10, rect.y + 5, rect.width - 20, rect.height - 8));
        GUILayout.BeginHorizontal();

        GUILayout.Label("PRISM Viewer", _headerStyle, GUILayout.Width(150), GUILayout.Height(34));
        GUILayout.Label(
            _selectedChar != null
                ? $"{CharacterDatabase.CharIdToName(_selectedChar)}  ·  ID {_selectedChar}"
                : "尚未选择角色",
            _lblStyle,
            GUILayout.Width(230));
        var loader = CharacterLoader.Instance;
        var model = loader != null ? loader.CurrentModel : null;
        GUILayout.Label(model != null ? model.name : "", _smallStyle, GUILayout.Width(220));
        GUILayout.FlexibleSpace();

        if (!string.IsNullOrEmpty(_playingAnim))
            GUILayout.Label($"Anim {_playingAnimLength:0.0}s  {GetCompactAnimationName(_playingAnim, 34)}", _smallStyle, GUILayout.Width(260));

        var logLabel = PrismInGameLogConsole.ErrorCount > 0
            ? $"Log({PrismInGameLogConsole.ErrorCount})"
            : "Log";
        if (GUILayout.Button(logLabel, _segmentStyle, GUILayout.Width(76), GUILayout.Height(32)))
            PrismInGameLogConsole.Toggle();
        var orbit = Camera.main != null ? Camera.main.GetComponent<OrbitCamera>() : Object.FindFirstObjectByType<OrbitCamera>();
        if (orbit != null && GUILayout.Button(
                new GUIContent("?", "显示相机操作帮助"),
                _segmentStyle,
                GUILayout.Width(36),
                GUILayout.Height(32)))
            orbit.ToggleHud();

        var wasEnabled = GUI.enabled;
        var exportBusy = _exportBusy || FbxExporter.IsExportBusy;
        var canExportModel = !exportBusy && model != null;
        GUI.enabled = wasEnabled && canExportModel;
        var exportLabel = exportBusy
            ? $"导出中 {FbxExporter.Progress01 * 100f:0}%"
            : model != null
                ? FbxExporter.ShouldExportAnimation(model) ? "导出模型和动作" : "导出 T-Pose"
                : string.IsNullOrEmpty(_selectedChar) ? "先选择角色" : "模型加载中…";
        var exportStyle = canExportModel || exportBusy ? _primaryBtnStyle : _segmentStyle;
        if (GUILayout.Button(exportLabel, exportStyle, GUILayout.Width(142), GUILayout.Height(32)))
            ExportCurrentModelFbx();

        GUI.enabled = wasEnabled && !exportBusy && loader != null && loader.CurrentScene != null;
        if (GUILayout.Button("导出场景", _segmentStyle, GUILayout.Width(96), GUILayout.Height(32)))
            ExportCurrentSceneFbx();

        GUI.enabled = wasEnabled;
        if (AnimationPlayer.Instance != null && !string.IsNullOrEmpty(_playingAnim) &&
            GUILayout.Button("停止", _segmentStyle, GUILayout.Width(62), GUILayout.Height(32)))
            AnimationPlayer.Instance.Stop();

        GUILayout.EndHorizontal();
        GUILayout.EndArea();
    }

    void ExportCurrentModelFbx(bool? exportAnimation = null)
    {
        if (_exportBusy || FbxExporter.IsExportBusy)
        {
            _exportStatus = "Export already running";
            return;
        }

        var loader = CharacterLoader.Instance;
        GameObject model = null;

        if (loader != null)
            model = loader.CurrentModel;
        else
            Debug.LogWarning("[UI] CharacterLoader.Instance is null; falling back to scene CharacterModel lookup");

        if (model == null)
        {
            var existing = GameObject.Find("CharacterModel");
            if (existing != null)
            {
                Debug.Log("[UI] Found CharacterModel via Find, exporting current scene instance");
                model = existing;
            }
        }

        var exportRoot = model != null ? model : loader?.CurrentScene;
        if (exportRoot != null)
        {
            Debug.Log($"[UI] Export model root={exportRoot.name} (deferred to next Update)");
            QueueExport(FbxExporter.ExportCurrentModelRoutine(exportRoot,
                exportAnimation ?? FbxExporter.ShouldExportAnimation(model)));
        }
        else
        {
            _exportStatus = "No model/scene to export";
            Debug.LogWarning($"[UI] No model or scene to export. Loader={loader != null}, ModelRoot={loader?.CurrentModel}, SceneRoot={loader?.CurrentScene}");
        }
    }

    void ExportCurrentSceneFbx()
    {
        if (_exportBusy || FbxExporter.IsExportBusy)
        {
            _exportStatus = "Export already running";
            return;
        }

        var scene = CharacterLoader.Instance?.GetSceneExportRoot();
        if (scene != null)
        {
            Debug.Log($"[UI] Export scene root={scene.name} (deferred to next Update)");
            QueueExport(FbxExporter.ExportCurrentModelRoutine(scene));
        }
        else
        {
            _exportStatus = "No scene to export";
            Debug.LogWarning("[UI] No scene to export");
        }
    }

    void QueueExport(System.Collections.IEnumerator export)
    {
        _exportBusy = true;
        FbxExporter.ClearProgress();
        FbxExporter.ReportProgress("准备导出", 0.01f);
        _pendingExport = export;
    }

    System.Collections.IEnumerator RunExport(System.Collections.IEnumerator export)
    {
        yield return null;
        try
        {
            System.Exception exportError = null;
            while (true)
            {
                var moved = false;
                try
                {
                    moved = export.MoveNext();
                }
                catch (System.Exception ex)
                {
                    exportError = ex;
                }
                if (exportError != null || !moved)
                    break;
                yield return export.Current;
            }

            if (exportError != null)
            {
                _exportStatus = "导出失败：" + exportError.Message;
                ShowExportToast("导出失败 · 请打开日志查看原因", false);
                Debug.LogException(exportError);
            }
            else
            {
                _exportStatus = FbxExporter.LastStatus;
                var output = FbxExporter.LastOutputPath;
                var status = FbxExporter.LastStatus ?? "";
                var failed = status.IndexOf("失败", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                             status.IndexOf("failed", System.StringComparison.OrdinalIgnoreCase) >= 0;
                var success = !failed && !string.IsNullOrEmpty(output) && File.Exists(output);
                ShowExportToast(
                    success
                        ? "导出完成 · " + Path.GetFileName(output)
                        : "导出未完成 · 请打开日志查看原因",
                    success);
            }
        }
        finally
        {
            (export as System.IDisposable)?.Dispose();
            _exportBusy = false;
            _exportCoroutine = null;
        }
    }

    void ShowExportToast(string message, bool success)
    {
        _toastMessage = message ?? "";
        _toastSuccess = success;
        _toastStartedAt = Time.unscaledTime;
        _toastUntil = _toastStartedAt + 8f;
    }

    Rect GetExportToastRect()
    {
        var preview = WardrobeLayout(Screen.width, Screen.height, _wardrobePanelOpen, WardrobeActionsVisible).Preview;
        var bottom = _sosTimelineRect.height > 0 ? _sosTimelineRect.y
            : _wardrobeToolsRect.height > 0 ? _wardrobeToolsRect.y : preview.yMax;
        return new Rect(preview.x, Mathf.Max(preview.y, bottom - 64f), Mathf.Min(430f, preview.width), 54f);
    }

    void DrawExportToast()
    {
        if (string.IsNullOrEmpty(_toastMessage)) return;

        var now = Time.unscaledTime;
        if (now >= _toastUntil)
        {
            _toastMessage = "";
            return;
        }

        var alpha = Mathf.Clamp01((now - _toastStartedAt) / 0.18f) *
                    Mathf.Clamp01((_toastUntil - now) / 0.14f);
        var rect = GetExportToastRect();
        var previousColor = GUI.color;
        GUI.color = new Color(1f, 1f, 1f, alpha);
        GUI.Box(rect, GUIContent.none, _toastStyle);
        GUILayout.BeginArea(new Rect(rect.x + 12f, rect.y + 7f, rect.width - 20f, rect.height - 12f));
        GUILayout.BeginHorizontal();

        var previousContentColor = GUI.contentColor;
        GUI.contentColor = _toastSuccess
            ? new Color32(19, 111, 82, 255)
            : new Color32(159, 45, 58, 255);
        GUILayout.Label(_toastMessage, _lblStyle, GUILayout.Height(34));
        GUI.contentColor = previousContentColor;
        GUILayout.FlexibleSpace();

        if (_toastSuccess && GUILayout.Button("打开文件夹", _segmentStyle, GUILayout.Width(96), GUILayout.Height(32)))
            OpenExportFolder();
        if (GUILayout.Button("×", _segmentStyle, GUILayout.Width(34), GUILayout.Height(32)))
            _toastMessage = "";

        GUILayout.EndHorizontal();
        GUILayout.EndArea();
        GUI.color = previousColor;
    }

    void DrawViewportEmptyState(float leftWidth, float topHeight)
    {
        var viewportLeft = leftWidth + 28f;
        var viewportWidth = Mathf.Max(240f, Screen.width - viewportLeft - 18f);
        var cardWidth = Mathf.Min(460f, viewportWidth - 24f);
        var cardHeight = 116f;
        var rect = new Rect(
            viewportLeft + (viewportWidth - cardWidth) * 0.5f,
            topHeight + Mathf.Max(28f, (Screen.height - topHeight - cardHeight) * 0.42f),
            cardWidth,
            cardHeight);
        GUI.Box(rect, GUIContent.none, _toolbarStyle);
        GUI.Label(
            new Rect(rect.x + 22f, rect.y + 18f, rect.width - 44f, rect.height - 36f),
            "从左侧选择一个角色\n随后可以加载服装、动画并直接导出 Blender 文件",
            _emptyStateStyle);
    }

    void UpdatePointerOverUi(float leftWidth, float rightWidth, float topHeight, bool hasRightPanel)
    {
        var mouse = Input.mousePosition;
        var guiMouse = new Vector2(mouse.x, Screen.height - mouse.y);
        var topRect = new Rect(10, 4, Screen.width - 20, topHeight);
        var leftRect = new Rect(10, topHeight + 8, leftWidth, Screen.height - topHeight - 18);
        var rightRect = new Rect(Screen.width - rightWidth - 10, topHeight + 8, rightWidth, Screen.height - topHeight - 18);
        var toastRect = string.IsNullOrEmpty(_toastMessage) ? new Rect() : GetExportToastRect();
        PointerOverUi = topRect.Contains(guiMouse) || leftRect.Contains(guiMouse) ||
                        (hasRightPanel && rightRect.Contains(guiMouse)) || toastRect.Contains(guiMouse);
    }

    private void DrawLeftPanel(float width, float topHeight)
    {
        float height = Screen.height - topHeight - 18;
        var rect = new Rect(10, topHeight + 8, width, height);
        GUI.Box(rect, GUIContent.none, _panelStyle);
        GUILayout.BeginArea(new Rect(rect.x + 8, rect.y + 8, rect.width - 16, rect.height - 16));

        DrawSectionHeader($"角色 ({_charIds.Count})");
        GUILayout.BeginHorizontal();
        GUILayout.Label("搜索", _smallStyle, GUILayout.Width(42));
        _characterSearch = GUILayout.TextField(_characterSearch ?? "", _searchStyle, GUILayout.Height(28));
        if (!string.IsNullOrEmpty(_characterSearch) && GUILayout.Button("X", _btnStyle, GUILayout.Width(28), GUILayout.Height(24)))
            _characterSearch = "";
        GUILayout.EndHorizontal();
        GUILayout.Space(4);

        var listWasEnabled = GUI.enabled;
        GUI.enabled = listWasEnabled && _defaultPartLoader == null && _manualPartLoader == null;
        _charScroll = GUILayout.BeginScrollView(_charScroll);
        foreach (var id in _charIds.Where(MatchesCharacterSearch))
        {
            var style = id == _selectedChar || id == _pendingCharacterId ? _boxStyle : _btnStyle;
            if (GUILayout.Button($"{id.PadLeft(2, '0')}  {CharacterDatabase.CharIdToName(id)}", style, GUILayout.Height(34)))
                QueueCharacterSelection(id);
            if (id == _selectedChar || id == _pendingCharacterId)
                DrawGoldCornerMarks(GUILayoutUtility.GetLastRect());
        }
        GUILayout.EndScrollView();
        GUI.enabled = listWasEnabled;
        if (_defaultPartLoader != null || _manualPartLoader != null)
            GUILayout.Label("正在加载角色资源，请稍候…", _smallStyle, GUILayout.Height(22));
        GUILayout.EndArea();
    }

    internal void QueueCharacterSelection(string id)
    {
        if (string.IsNullOrEmpty(id) ||
            (id == _selectedChar && _selectedBody >= 0 && string.IsNullOrEmpty(_pendingCharacterId)))
            return;
        _pendingCharacterId = id;
        _wardrobeCharacterDrawer = false;
        _pendingCharacterApplyAt = Time.unscaledTime + 0.25f;
        _exportStatus = "准备加载 " + CharacterDatabase.CharIdToName(id);
    }

    bool MatchesCharacterSearch(string id)
    {
        if (string.IsNullOrWhiteSpace(_characterSearch))
            return true;
        var text = _characterSearch.Trim();
        return id.PadLeft(2, '0').IndexOf(text, System.StringComparison.OrdinalIgnoreCase) >= 0 ||
               CharacterDatabase.CharIdToName(id).IndexOf(text, System.StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void DrawRightPanel(Rect rect)
    {
        GUILayout.BeginArea(rect);

        var sceneTab = IsSceneTab(_rightTab);
        var hasSelectedCharacter = !string.IsNullOrEmpty(_selectedChar);

        var sectionHeight = rect.height - 12f;
        if (!hasSelectedCharacter && !sceneTab)
        {
            GUILayout.Label("选择角色后开始装扮", _emptyStateStyle, GUILayout.Height(47));
            GUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("选择角色", _primaryBtnStyle, GUILayout.Width(112), GUILayout.Height(32)))
                ToggleWardrobeCharacterDrawer();
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
            return;
        }

        switch (_rightTab)
        {
            case 0:
                DrawExpressionControls(sectionHeight);
                break;
            case 1:
                _selectedHair = DrawPartList(_hairs, _selectedHair, ref _hairScroll, ref _hairSearch, "Hair", sectionHeight, _hairVisible,
                    visible =>
                    {
                        _hairVisible = visible;
                        if (CharacterLoader.Instance != null) CharacterLoader.Instance.HairVisible = visible;
                    },
                    index =>
                    {
                        CancelDefaultPartLoad();
                        _selectedHair = index;
                        _hairVisible = true;
                        StartManualPartLoad(LoadHairManualAsync(index));
                    });
                break;
            case 2:
                DrawWardrobeBodyList(rect.width, sectionHeight);
                break;
            case 3:
                var faceLoader = CharacterLoader.Instance;
                if (faceLoader != null && faceLoader.HasHeadBlushOverlay)
                {
                    var blush = GUILayout.Toggle(faceLoader.HeadBlushVisible, "附加腮红", _toggleStyle, GUILayout.Height(24));
                    if (blush != faceLoader.HeadBlushVisible) faceLoader.HeadBlushVisible = blush;
                    sectionHeight -= 26f;
                }
                DrawAccessoryList(_accessories, _selectedAccessories, ref _accessoryScroll, sectionHeight, _accessoryVisible,
                    visible =>
                    {
                        _accessoryVisible = visible;
                        if (CharacterLoader.Instance != null) CharacterLoader.Instance.AccessoryVisible = visible;
                    },
                    (index, enabled) =>
                    {
                        CancelDefaultPartLoad();
                        var key = GetAccessoryKey(_accessories[index], index);
                        if (enabled)
                        {
                            _accessoryVisible = true;
                            StartManualPartLoad(LoadAccessoryManualAsync(key, index));
                        }
                        else
                        {
                            CharacterLoader.Instance?.ClearAccessory(key);
                        }
                    });
                break;
            case 4:
                DrawAnimationList();
                break;
            case SceneMvTab:
                DrawSceneMv(rect.width, CharacterLoader.Instance);
                break;
            case 6:
                _previewLightScroll = GUILayout.BeginScrollView(_previewLightScroll);
                DrawLightControls();
                GUILayout.EndScrollView();
                break;
            case ScenePartsTab:
                DrawSceneModels(sectionHeight, CharacterLoader.Instance);
                break;
        }

        GUILayout.EndArea();
    }

    Vector2 _previewLightScroll;

    void DrawLightControls()
    {
        EnsurePreviewLight();

        GUILayout.Label("角色材质", _workspaceSection);
        GUILayout.Space(2);
        var loader = CharacterLoader.Instance;
        if (loader != null)
        {
            GUILayout.Label("游戏材质（眼睛使用兼容着色器）", _smallStyle);
            var outline = GUILayout.Toggle(GameRenderParity.OutlineEnabled, "角色描边", _toggleStyle, GUILayout.Height(22));
            if (outline != GameRenderParity.OutlineEnabled)
            {
                GameRenderParity.OutlineEnabled = outline;
                RecoveredPrismRendererFeature.InvalidateDrawList();
            }
        }

        var previousEnabled = GUI.enabled;
        GUI.enabled = previousEnabled && PrismSoftOverlayPreview.IsStandAlonePreview && CharacterLoader.UseOriginalGameShaders;
        var wardrobeState = _wardrobeLighting.IsActive ? "已生效" : _gameWardrobeLighting ? "待生效" : "已关闭";
        var wardrobeLight = GUILayout.Toggle(_gameWardrobeLighting,
            $"游戏换装室光照 + Bloom · {wardrobeState}", _toggleStyle, GUILayout.Height(22));
        if (wardrobeLight != _gameWardrobeLighting)
            SetGameWardrobeLighting(wardrobeLight);
        if (_gameWardrobeLighting && (loader?.CurrentScene != null || loader?.IsSceneLoadPending == true))
            GUILayout.Label("当前显示场景；清除场景后恢复换装室光照。", _smallStyle);
        var softState = !PrismSoftOverlayPreview.Requested ? "已关闭" :
            PrismSoftOverlayPreview.LastCompositeFrame >= Mathf.Max(0, Time.frameCount - 1) ? "已生效" : "待生效";
        var softOverlay = GUILayout.Toggle(PrismSoftOverlayPreview.Requested,
            $"冬优子 MV · 普通镜头柔光预览 · {softState}", _toggleStyle, GUILayout.Height(22));
        if (softOverlay != PrismSoftOverlayPreview.Requested)
        {
            if (softOverlay && _gameWardrobeLighting) SetGameWardrobeLighting(false);
            PrismSoftOverlayPreview.Requested = softOverlay;
        }
        GUI.enabled = previousEnabled;
        if (softOverlay)
            GUILayout.Label("仅使用原版柔光参数，不含舞台、景深和游戏调色。", _smallStyle);

        if (_wardrobeLighting.IsActive)
        {
            GUILayout.Space(10);
            GUILayout.Label("当前光照：原版换装室", _lblStyle);
            GUILayout.Label($"主光 {PrismWardrobeLighting.KeyIntensity:0.00}  ·  Bloom 强度 {PrismWardrobeLighting.BloomIntensity:0.00}  ·  阈值 {PrismWardrobeLighting.BloomThreshold:0.00}", _smallStyle);
            GUILayout.Label("Bloom 只让超过阈值的亮部产生光晕，不会整体提亮。", _smallStyle);
            return;
        }

        GUILayout.Space(10);
        GUILayout.Label("主光 / 环境色（天空盒仅作背景）", _lblStyle);
        GUILayout.Label("游戏自阴影方向独立于主光；Yaw / Pitch 不改变其投射方向。", _smallStyle);
        GUILayout.Space(4);

        var changed = false;
        var sceneLighting = loader?.SceneLighting;
        if (sceneLighting != null)
        {
            var manual = GUILayout.Toggle(_manualSceneLighting, "手动预览主光及补光", _toggleStyle, GUILayout.Height(22));
            changed |= _manualSceneLighting != manual;
            _manualSceneLighting = manual;
            GUILayout.Label(UsingAuthoredSceneKey
                ? "当前主光：场景资源自带方向灯。"
                : "当前主光：Viewer 预览灯。", _smallStyle);
        }
        var wasEnabled = GUI.enabled;
        GUI.enabled = wasEnabled && !UsingAuthoredSceneKey;
        changed |= DrawSlider("Yaw", ref _lightYaw, -180f, 180f);
        changed |= DrawSlider("Pitch", ref _lightPitch, -20f, 85f);
        changed |= DrawSlider("Key", ref _lightIntensity, 0f, 6f);

        GUILayout.Space(8);
        GUILayout.Label("主光颜色", _smallStyle);
        changed |= DrawSlider("R", ref _lightColor.r, 0f, 1f);
        changed |= DrawSlider("G", ref _lightColor.g, 0f, 1f);
        changed |= DrawSlider("B", ref _lightColor.b, 0f, 1f);
        _lightColor.a = 1f;
        GUI.enabled = wasEnabled;
        changed |= DrawSlider("Ambient", ref _ambientIntensity, 0f, 1.5f);
        GUI.enabled = wasEnabled;
        if (sceneLighting != null && _manualSceneLighting)
        {
            changed |= DrawSlider("Scene Fill", ref _sceneFillIntensity, 0f, 60f);
            changed |= DrawSlider("Scene Rim", ref _sceneRimIntensity, 0f, 4f);
            GUILayout.Label("补光只影响支持额外灯光的材质，无光照预览材质不受影响。", _smallStyle);
        }

        if (changed)
            ApplyPreviewLight();

        var gameAmbient = Shader.GetGlobalVector("_SaturateLightColorAmbientSky");
        if (CharacterLoader.UseOriginalGameShaders && gameAmbient.x >= .999f && gameAmbient.y >= .999f && gameAmbient.z >= .999f)
            GUILayout.Label(UsingAuthoredSceneKey
                ? "游戏材质的环境色已达上限；可切到手动预览并降低 Key。"
                : "游戏材质的环境色已达上限；先降低 Key，再调 Ambient。", _smallStyle);

        GUILayout.Space(8);
        if (GUILayout.Button("Reset Light", _btnStyle, GUILayout.Height(30)))
        {
            _lightYaw = -30f;
            _lightPitch = 50f;
            _lightIntensity = 1.45f;
            _ambientIntensity = 0.92f;
            _sceneFillIntensity = 12f;
            _sceneRimIntensity = 0.55f;
            _lightColor = Color.white;
            _manualSceneLighting = false;
            SetGameWardrobeLighting(DefaultGameWardrobeLighting);
        }
    }

    bool DrawSlider(string label, ref float value, float min, float max)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label($"{label} {value:0.00}", _smallStyle, GUILayout.Width(110));
        var next = GUILayout.HorizontalSlider(value, min, max);
        GUILayout.EndHorizontal();

        if (Mathf.Abs(next - value) < 0.0001f)
            return false;

        value = next;
        return true;
    }

    bool UsingAuthoredSceneKey => !_manualSceneLighting &&
        CharacterLoader.Instance?.SceneLighting?.AuthoredKey is { } key && key != null && key.isActiveAndEnabled;

    internal void RefreshSceneLighting()
    {
        if (_previewLight == null) EnsurePreviewLight();
        else ApplyPreviewLight();
    }

    internal void SetGameWardrobeLighting(bool enabled)
    {
        _gameWardrobeLighting = enabled;
        if (enabled) PrismSoftOverlayPreview.Requested = false;
        RefreshSceneLighting();
    }

    Camera GetWardrobeLightingCamera() =>
        isActiveAndEnabled && _gameWardrobeLighting && PrismSoftOverlayPreview.IsStandAlonePreview &&
        CharacterLoader.UseOriginalGameShaders ? Camera.main : null;

    void EnsurePreviewLight()
    {
        if (_previewLight != null) return;

        var existing = GameObject.Find("Prism Preview Light");
        if (existing != null)
            _previewLight = existing.GetComponent<Light>();

        if (_previewLight == null)
        {
            var stage = CharacterLoader.Instance?.CurrentScene;
            _previewLight = FindObjectsByType<Light>(FindObjectsSortMode.None)
                .FirstOrDefault(l => l != null && l.type == LightType.Directional &&
                    (stage == null || !l.transform.IsChildOf(stage.transform)));
        }

        if (_previewLight == null)
        {
            var go = new GameObject("Prism Preview Light");
            _previewLight = go.AddComponent<Light>();
            _previewLight.type = LightType.Directional;
        }

        _previewLight.gameObject.name = "Prism Preview Light";
        _previewLight.type = LightType.Directional;
        ApplyPreviewLight();
    }

    void ApplyPreviewLight()
    {
        if (_previewLight == null) return;

        var wardrobeCamera = GetWardrobeLightingCamera();
        if (wardrobeCamera != null)
        {
            _wardrobeLighting.Enable(wardrobeCamera, _previewLight);
            _wardrobeLighting.Apply(_sdMode);
            return;
        }
        _wardrobeLighting.Disable();

        _previewLight.transform.rotation = Quaternion.Euler(_lightPitch, _lightYaw, 0f);
        _previewLight.intensity = _lightIntensity;
        _previewLight.color = _lightColor;
        _previewLight.shadows = LightShadows.Soft;
        _previewLight.shadowStrength = 0.18f;
        var sceneLighting = CharacterLoader.Instance?.SceneLighting;
        var authored = UsingAuthoredSceneKey;
        _previewLight.enabled = !authored;
        RenderSettings.sun = authored ? sceneLighting.AuthoredKey : _previewLight;
        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.86f, 0.88f, 0.94f, 1f) * _ambientIntensity;
        RenderSettings.reflectionIntensity = Mathf.Clamp01(_ambientIntensity * 0.35f);

        sceneLighting?.ApplyExtras(_manualSceneLighting, _lightYaw, _sceneRimIntensity, _sceneFillIntensity);
    }

    void DrawAnimationList()
    {
        EnsureAnimationClassificationStarted();
        MoveVerifiedLipAnimations();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button($"短动作 · {_shortAnimations.Count}",
                _animationDurationTab == 0 ? _segmentSelectedStyle : _segmentStyle, GUILayout.Height(29)))
            _animationDurationTab = 0;
        if (GUILayout.Button($"长动作 · {_longAnimations.Count}",
                _animationDurationTab == 1 ? _segmentSelectedStyle : _segmentStyle, GUILayout.Height(29)))
            _animationDurationTab = 1;
        if (GUILayout.Button($"Live · {_liveAnimations.Count}",
                _animationDurationTab == 2 ? _segmentSelectedStyle : _segmentStyle, GUILayout.Height(29)))
            _animationDurationTab = 2;
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        _animationSearch = WorkspaceSearch("搜索动作名称或编号", "WorkspaceAnimationSearch", _animationSearch);
        if (!string.IsNullOrEmpty(_animationSearch) && GUILayout.Button("清除", _segmentStyle, GUILayout.Width(55), GUILayout.Height(32)))
            _animationSearch = "";
        GUILayout.EndHorizontal();

        if (!_animationClassificationReady)
            GUILayout.Label($"正在分类... {_animationClassifyDone}/{_animationClassifyTotal}", _smallStyle);
        else
            GUILayout.Label(_animationCatalogStatus ?? "仅显示已验证的人形身体片段", _smallStyle);

        var player = AnimationPlayer.Instance;
        if (player != null && !string.IsNullOrEmpty(player.LastPlaybackError))
            GUILayout.Label(player.LastPlaybackError, _smallStyle);
        if (player != null && player.CurrentLipClip != null)
            GUILayout.Label($"口型预览 {player.CurrentLipClip.length:0.0}s · 不改变身体姿势 · {player.CurrentLipClip.name}", _smallStyle);
        if (player != null && player.IsPreviewActive && player.CurrentClip != null && player.CurrentLipClip == null)
        {
            var bodyClip = player.CurrentClip;
            GUILayout.Label($"播放中 · {GetCompactAnimationName(bodyClip.name, 42)} · {bodyClip.length:0.0} 秒", SceneStatusStyle);
        }

        GUILayout.BeginHorizontal();
        if (player != null && GUILayout.Button("停止动画", _segmentStyle, GUILayout.Width(88), GUILayout.Height(28)))
            AnimationPlayer.Instance.Stop();
        if (player != null)
            player.PreviewFootStabilizer = GUILayout.Toggle(player.PreviewFootStabilizer, "预览脚底防滑", _toggleStyle, GUILayout.Height(28));
        GUILayout.EndHorizontal();

        var visibleAnimations = FilteredAnimationRows();
        GUILayout.Label($"筛选结果 {visibleAnimations.Count}", _smallStyle);
        var viewport = GUILayoutUtility.GetRect(0, 65f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
        const float rowHeight = 34f;
        _animScroll = GUI.BeginScrollView(viewport, _animScroll, new Rect(0, 0, Mathf.Max(1, viewport.width - 20), visibleAnimations.Count * rowHeight));
        // The all-character library contains thousands of clips. Draw only the
        // visible rows; IMGUI must not create a button for every clip each event.
        var first = Mathf.Max(0, Mathf.FloorToInt(_animScroll.y / rowHeight));
        var last = Mathf.Min(visibleAnimations.Count, first + Mathf.CeilToInt(viewport.height / rowHeight) + 1);
        for (var index = first; index < last; index++)
        {
            var item = visibleAnimations[index];
            var style = item.displayName == _playingAnim ? _boxStyle : _btnStyle;
            var button = new Rect(0, index * rowHeight, Mathf.Max(1, viewport.width - 22), 30);
            var lenLabel = item.length > 0.05f ? $"{item.length:0.0}s" : "—";
            if (WardrobeTooltipButton(button, "", $"{item.displayName}\n{item.entry.BundleName}", style))
            {
                _playingAnim = item.displayName;
                _playingAnimLength = item.length;
                _playingAnimHuman = item.humanMotion;
                if (AnimationPlayer.Instance != null)
                    AnimationPlayer.Instance.PlayAsync(item.entry.BundleName, item.loadName, requireHumanoid: true);
            }
            GUI.Label(new Rect(button.x + 10, button.y, Mathf.Max(1, button.width - 66), button.height),
                item.displayName, _workspaceClippedLabel);
            GUI.Label(new Rect(button.xMax - 53, button.y + 5, 45, 20), lenLabel, _smallStyle);
        }
        GUI.EndScrollView();
    }

    void MoveVerifiedLipAnimations()
    {
        if (_animationRoleRevision == PrismAnimationClipRoles.Revision) return;
        _animationRoleRevision = PrismAnimationClipRoles.Revision;
        foreach (var list in new[] { _shortAnimations, _longAnimations, _liveAnimations })
            for (var i = list.Count - 1; i >= 0; i--)
            {
                var item = list[i];
                var role = PrismAnimationClipRoles.Get(item.entry.BundleName, item.loadName);
                if (role != PrismAnimationClipRole.Lip && role != PrismAnimationClipRole.Generic) continue;
                list.RemoveAt(i);
                InvalidateAnimationFilter();
                if (role == PrismAnimationClipRole.Lip && !_lipAnimations.Any(value => value.entry.BundleName == item.entry.BundleName && value.loadName == item.loadName))
                    _lipAnimations.Add(item);
            }
        _lipAnimations.Sort((a, b) => string.Compare(a.displayName, b.displayName, System.StringComparison.OrdinalIgnoreCase));
    }

    void EnsureAnimationClassificationStarted()
    {
        if (_animationClassificationReady || _animationClassifier != null)
            return;
        if (CharacterDatabase.Instance == null || !CharacterDatabase.Instance.IsLoaded)
            return;

        _animationClassifier = StartCoroutine(DelayedClassifyAnimations());
    }


    void SortAnimationLists()
    {
        _shortAnimations.Sort((a, b) =>
        {
            var c = a.length.CompareTo(b.length);
            return c != 0 ? c : string.Compare(a.displayName, b.displayName, System.StringComparison.OrdinalIgnoreCase);
        });
        _longAnimations.Sort((a, b) =>
        {
            var c = a.length.CompareTo(b.length);
            return c != 0 ? c : string.Compare(a.displayName, b.displayName, System.StringComparison.OrdinalIgnoreCase);
        });
        _liveAnimations.Sort((a, b) =>
        {
            var aFullLive = IsFullLiveChoreography(a.displayName);
            var bFullLive = IsFullLiveChoreography(b.displayName);
            if (aFullLive != bFullLive) return aFullLive ? -1 : 1;
            return string.Compare(a.displayName, b.displayName, System.StringComparison.OrdinalIgnoreCase);
        });
    }

    static bool IsLikelyLongAnimationName(string clipName)
    {
        if (string.IsNullOrEmpty(clipName)) return false;
        var lower = clipName.ToLowerInvariant();
        return lower.Contains("dancelesson") ||
               lower.Contains("normaldance") ||
               (lower.StartsWith("motr_live") && !lower.Contains("_short"));
    }


    static bool IsLiveBodyAnimationClip(string clipName)
    {
        if (string.IsNullOrEmpty(clipName)) return false;
        var lower = NormalizeAnimationClipName(clipName).ToLowerInvariant();
        if (IsNonBodyAnimationClip(lower)) return false;
        if (lower.StartsWith("motr_live")) return true;
        if (lower.Contains("dancelesson")) return true;
        if (lower.StartsWith("mota_") && lower.Contains("dance")) return true;
        if (lower.StartsWith("motsd_") && lower.Contains("dance")) return true;
        if (lower.StartsWith("chara_initial_normaldance")) return true;
        if (IsRunwayBodyAnimationClip(lower)) return true;
        // Full Live choreography clips use the same numeric song key as their
        // Live scene, for example 019_FuySOS (131.767 seconds at 60 FPS).
        return Regex.IsMatch(lower, @"^\d{3}_[a-z0-9]+$");
    }

    static bool IsRunwayBodyAnimationClip(string lowerClipName)
    {
        if (string.IsNullOrEmpty(lowerClipName)) return false;
        lowerClipName = NormalizeAnimationClipName(lowerClipName).ToLowerInvariant();
        // Shiny Runway / DressO body clips are stored as BodyAnimationAsset
        // bundles next to a real AnimationClip, e.g.
        // 900_DressO_03_Normal_00_walk.anim. They are not selected-character
        // clips, but they are the actual body motions used by the Runway scene.
        return lowerClipName.StartsWith("900_dresso_") &&
               !lowerClipName.EndsWith("_root") &&
               !lowerClipName.EndsWith("_exp") &&
               (lowerClipName.Contains("_walk") || lowerClipName.Contains("_pose"));
    }

    static bool IsFullLiveChoreography(string clipName)
    {
        return !string.IsNullOrEmpty(clipName) &&
               Regex.IsMatch(NormalizeAnimationClipName(clipName), @"^\d{3}_[A-Za-z0-9]+$", RegexOptions.IgnoreCase);
    }

    static void AddKnownLiveAnimation(List<CharacterDatabase.BundleEntry> entries,
        string bundleHash, string clipName, string assetPath)
    {
        if (entries == null || string.IsNullOrEmpty(bundleHash) ||
            entries.Any(e => e != null && e.BundleName == bundleHash))
            return;

        entries.Add(new CharacterDatabase.BundleEntry
        {
            file = bundleHash,
            assets = new List<CharacterDatabase.AssetInfo>
            {
                new CharacterDatabase.AssetInfo { type = "AnimationClip", name = clipName },
                new CharacterDatabase.AssetInfo { type = "AssetBundle", name = assetPath }
            },
            containers = new List<string> { assetPath }
        });
        Debug.Log($"[UI] Added known Live animation missing from prism index: {clipName} ({bundleHash})");
    }

    static string NormalizeAnimationClipName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        value = value.Replace('\\', '/');
        var slash = value.LastIndexOf('/');
        if (slash >= 0) value = value.Substring(slash + 1);
        if (value.EndsWith(".anim", System.StringComparison.OrdinalIgnoreCase))
            value = value.Substring(0, value.Length - 5);
        return value.Trim();
    }

    static bool IsNonBodyAnimationClip(string clipName)
    {
        if (string.IsNullOrEmpty(clipName)) return true;
        var lower = NormalizeAnimationClipName(clipName).ToLowerInvariant();
        return lower.EndsWith("_root") || lower.EndsWith("_exp") || lower.EndsWith("_expression") ||
               lower.Contains("picture_") || lower.StartsWith("picture") ||
               lower.Contains("_eye") || lower.Contains("eye_") ||
               lower.Contains("_lip") || lower.Contains("lip_") ||
               lower.Contains("facial") || lower.Contains("eyebrow") ||
               lower.Contains("camera") || lower.Contains("cinemachine") ||
               lower.Contains("attachbonetarget") || lower.Contains("attach_bone_target") ||
               lower.EndsWith("_prop") || lower.Contains("proptarget");
    }

    static string GetCompactAnimationName(string name, int maxLength)
    {
        if (string.IsNullOrEmpty(name)) return "(unnamed)";
        var compact = name;
        string[] prefixes = { "chara_initial_", "MotR_", "Mota_", "Mot_" };
        foreach (var prefix in prefixes)
        {
            if (!compact.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase)) continue;
            compact = compact.Substring(prefix.Length);
            break;
        }
        if (compact.Length <= maxLength) return compact;
        return compact.Substring(0, Mathf.Max(1, maxLength - 1)) + "…";
    }

    static bool IsTimelinePlayableBundle(CharacterDatabase.BundleEntry entry)
    {
        if (entry?.containers == null) return false;
        return entry.containers.Any(c => !string.IsNullOrEmpty(c) &&
            c.EndsWith(".playable", System.StringComparison.OrdinalIgnoreCase));
    }

    static string GetAnimationClipLoadName(CharacterDatabase.BundleEntry entry, string clipName)
    {
        var assetPath = FindAnimationAssetPath(entry?.assets, clipName);
        if (!string.IsNullOrEmpty(assetPath)) return assetPath;

        if (entry?.containers != null)
        {
            foreach (var container in entry.containers)
            {
                if (IsAnimationAssetPathForClip(container, clipName))
                    return container;
            }
        }

        return clipName;
    }

    static string FindAnimationAssetPath(List<CharacterDatabase.AssetInfo> assets, string clipName)
    {
        if (assets == null) return null;
        foreach (var asset in assets)
        {
            if (asset == null || string.IsNullOrEmpty(asset.name)) continue;
            if (IsAnimationAssetPathForClip(asset.name, clipName))
                return asset.name;
        }
        return null;
    }

    static bool IsAnimationAssetPathForClip(string value, string clipName)
    {
        if (string.IsNullOrEmpty(value) || string.IsNullOrEmpty(clipName)) return false;
        if (!value.EndsWith(".anim", System.StringComparison.OrdinalIgnoreCase)) return false;

        var slash = value.LastIndexOf('/');
        var file = slash >= 0 ? value.Substring(slash + 1) : value;
        if (file.EndsWith(".anim", System.StringComparison.OrdinalIgnoreCase))
            file = file.Substring(0, file.Length - 5);

        return file.Equals(clipName, System.StringComparison.OrdinalIgnoreCase);
    }
    static string GetShortName(CharacterDatabase.BundleEntry entry)
    {
        var label = (entry.containers != null && entry.containers.Count > 0)
            ? entry.containers[0] : entry.file;
        if (label.Length > 32) label = label.Substring(0, 29) + "...";
        return label;
    }

    static string GetResourceRowLabel(CharacterDatabase.BundleEntry entry, string iconId)
    {
        var name = GetShortName(entry);
        var hash = GetShortHash(entry != null ? entry.BundleName : "");
        var id = !string.IsNullOrEmpty(iconId) ? iconId : ExtractIconIdFromEntry(entry);
        var prefix = !string.IsNullOrEmpty(id) ? $"{id}  " : "";
        return $"{prefix}{name}\n{hash}";
    }

    static string GetCompactResourceName(CharacterDatabase.BundleEntry entry, int maxLength, string title = null)
    {
        var name = GetShortName(entry);
        if (string.IsNullOrEmpty(name))
            return "(asset)";

        name = name
            .Replace("m_dress_", "")
            .Replace("m_head_", "")
            .Replace("m_hair_", "")
            .Replace(".prefab", "")
            .Replace(".fbx", "");

        if (string.Equals(title, "Body", System.StringComparison.OrdinalIgnoreCase))
        {
            var dressId = ExtractDressId(entry);
            if (!string.IsNullOrEmpty(dressId) && !name.StartsWith(dressId + "_", System.StringComparison.OrdinalIgnoreCase))
                name = dressId + "_" + name;
        }

        if (name.Length <= maxLength)
            return name;
        return name.Substring(0, Mathf.Max(1, maxLength - 1)) + "…";
    }

    static string GetShortHash(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";
        return value.Length <= 8 ? value : value.Substring(0, 8);
    }

    static string GetSceneDisplayName(CharacterDatabase.BundleEntry entry)
    {
        var prefab = GetScenePrefabName(entry);
        var root = GetSceneRootName(entry);
        var hash = entry != null ? entry.BundleName : "";

        var label = prefab;
        if (!string.IsNullOrEmpty(root) && !root.Equals(prefab, System.StringComparison.OrdinalIgnoreCase))
            label += $"  [{root}]";
        if (!string.IsNullOrEmpty(hash))
            label += $"  {hash}";

        if (label.Length > 72)
            label = label.Substring(0, 69) + "...";
        return label;
    }

    static string GetSceneDisplayNameCompact(CharacterDatabase.BundleEntry entry, int maxLength)
    {
        var verifiedName = GetVerifiedSceneName(entry);
        if (verifiedName != null)
            return verifiedName + " · " + System.IO.Path.GetFileName(CharacterDatabase.GetSceneContainerPath(entry));

        var prefab = GetScenePrefabName(entry);
        var root = GetSceneRootName(entry);
        var label = !string.IsNullOrEmpty(prefab) ? prefab : root;
        if (!string.IsNullOrEmpty(root) && !root.Equals(prefab, System.StringComparison.OrdinalIgnoreCase))
            label += $" [{root}]";

        if (string.IsNullOrEmpty(label))
            label = "(scene)";
        if (label.Length > maxLength)
            label = label.Substring(0, Mathf.Max(1, maxLength - 1)) + "…";
        return label;
    }

    static string GetScenePrefabName(CharacterDatabase.BundleEntry entry)
    {
        if (entry?.containers != null)
        {
            foreach (var c in entry.containers)
                if (!string.IsNullOrEmpty(c) &&
                    (c.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase) ||
                     c.EndsWith(".unity", System.StringComparison.OrdinalIgnoreCase)))
                    return c;
        }

        if (entry?.assets != null)
        {
            foreach (var asset in entry.assets)
                if (!string.IsNullOrEmpty(asset?.name) &&
                    (asset.name.EndsWith(".prefab", System.StringComparison.OrdinalIgnoreCase) ||
                     asset.name.EndsWith(".unity", System.StringComparison.OrdinalIgnoreCase)))
                    return asset.name;
        }

        return entry != null ? entry.file : "";
    }

    static string GetSceneRootName(CharacterDatabase.BundleEntry entry)
    {
        if (entry?.assets == null) return null;
        foreach (var asset in entry.assets)
        {
            if (asset == null || asset.type != "GameObject" || string.IsNullOrEmpty(asset.name)) continue;
            if (asset.name.IndexOf("stage", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                asset.name.IndexOf("mvscene", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                asset.name.IndexOf("bgmodel", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return asset.name;
        }

        return entry.assets.FirstOrDefault(a => a != null && a.type == "GameObject" && !string.IsNullOrEmpty(a.name))?.name;
    }

    static bool SceneMatchesSearch(CharacterDatabase.BundleEntry entry, string search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return true;

        var needle = search.Trim();
        var partName = GetScenePartName(entry);
        if (partName != null && partName.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        var verifiedName = GetVerifiedSceneName(entry);
        if (verifiedName != null && verifiedName.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0)
            return true;
        if (!string.IsNullOrEmpty(entry?.file) && entry.file.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0)
            return true;

        if (entry?.containers != null)
        {
            foreach (var container in entry.containers)
                if (!string.IsNullOrEmpty(container) && container.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
        }

        if (entry?.assets != null)
        {
            foreach (var asset in entry.assets)
                if (!string.IsNullOrEmpty(asset?.name) && asset.name.IndexOf(needle, System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
        }

        return false;
    }

    static string GetAccessoryKey(CharacterDatabase.BundleEntry entry, int index)
    {
        if (entry != null && !string.IsNullOrEmpty(entry.BundleName))
            return entry.BundleName;
        return "accessory_" + index;
    }

    static string GetAccessorySlotLabel(CharacterDatabase.BundleEntry entry)
    {
        var semantic = GetAccessorySemanticLabel(entry);
        if (!string.IsNullOrEmpty(semantic)) return semantic;

        var signature = ExtractAccessorySignature(entry);
        if (!string.IsNullOrEmpty(signature))
        {
            if (signature.Contains("_r1_")) return "Right Eye";
            if (signature.Contains("_l1_")) return "Left Eye";
        }

        var code = ExtractAccessoryCode(entry);
        if (string.IsNullOrEmpty(code)) return "Slot ?";
        var slot = code.Substring(0, 1);
        return slot switch
        {
            "0" => "Head",
            "1" => "Face/Glasses",
            "2" => "Earring",
            "3" => "Eye",
            "4" => "Hair",
            "8" => "Eye Part",
            "9" => "Makeup",
            _ => "Slot " + slot
        };
    }

    static string GetAccessorySemanticLabel(CharacterDatabase.BundleEntry entry)
    {
        if (entry?.assets == null) return null;

        foreach (var asset in entry.assets)
        {
            var name = asset?.name;
            if (string.IsNullOrEmpty(name)) continue;
            var lower = name.ToLowerInvariant();

            if (lower.Contains("glasses") || lower.Contains("glass"))
                return "Glasses";

            if (lower.Contains("eye_l") || lower.Contains("eyeleft") || lower.Contains("left_eye") || lower.Contains("eye-left"))
                return "Left Eye";

            if (lower.Contains("eye_r") || lower.Contains("eyeright") || lower.Contains("right_eye") || lower.Contains("eye-right"))
                return "Right Eye";
        }

        return null;
    }

    static string GetAccessorySortKey(CharacterDatabase.BundleEntry entry)
    {
        var code = ExtractAccessoryCode(entry);
        return (code ?? "99999") + "_" + (entry != null ? entry.BundleName : "");
    }

    void AutoLoadHeadAccessoriesForCurrentBody()
    {
        if (_selectedBody < 0 || _selectedBody >= _bodies.Count || CharacterLoader.Instance == null)
            return;

        var dressId = ExtractDressId(_bodies[_selectedBody]);
        if (string.IsNullOrEmpty(dressId))
            return;

        var bodyKey = _bodies[_selectedBody].BundleName ?? _selectedBody.ToString();
        var headFaceSlots = GetHeadFaceAccessorySlots();
        var signatureKey = "headface:" + dressId;
        if (_autoLoadedAccessoryBodyKey == bodyKey && _autoLoadedAccessorySignatureKey == signatureKey)
            return;

        var previouslySelectedHeadAccessories = _selectedAccessories
            .Where(i => i >= 0 && i < _accessories.Count && headFaceSlots.Contains(GetAccessorySlotPrefix(_accessories[i])))
            .ToList();

        foreach (var index in previouslySelectedHeadAccessories)
        {
            CharacterLoader.Instance.ClearAccessory(GetAccessoryKey(_accessories[index], index));
            _selectedAccessories.Remove(index);
        }

        for (int i = 0; i < _accessories.Count; i++)
        {
            if (!headFaceSlots.Contains(GetAccessorySlotPrefix(_accessories[i])))
                continue;

            if (ExtractAccessoryDressId(_accessories[i]) != dressId)
                continue;

            _selectedAccessories.Add(i);
            CharacterLoader.Instance.LoadAccessory(GetAccessoryKey(_accessories[i], i), _accessories[i]);
        }

        _autoLoadedAccessoryBodyKey = bodyKey;
        _autoLoadedAccessorySignatureKey = signatureKey;
    }

    void AutoLoadCoordinateAccessoriesForCurrentBody(HashSet<string> slots = null)
    {
        if (_selectedBody < 0 || _selectedBody >= _bodies.Count || CharacterLoader.Instance == null)
            return;

        var signatures = ExtractCoordinateAccessorySignatures(_bodies[_selectedBody], slots);
        var bodyKey = _bodies[_selectedBody].BundleName ?? _selectedBody.ToString();
        var signatureKey = (slots == null ? "all" : string.Join(",", slots.OrderBy(s => s))) + ":" + string.Join(",", signatures.OrderBy(s => s));
        if (signatures.Count > 0 && _autoLoadedAccessoryBodyKey == bodyKey && _autoLoadedAccessorySignatureKey == signatureKey)
            return;

        if (signatures.Count == 0)
        {
            if (slots == null || slots.Contains("0"))
                AutoLoadHeadAccessoriesForCurrentBody();
            return;
        }

        var clearSlots = slots ?? new HashSet<string>(signatures.Select(GetAccessorySlotFromSignature).Where(s => !string.IsNullOrEmpty(s)));
        var previouslySelected = _selectedAccessories
            .Where(i => i >= 0 && i < _accessories.Count && clearSlots.Contains(GetAccessorySlotPrefix(_accessories[i])))
            .ToList();

        foreach (var index in previouslySelected)
        {
            CharacterLoader.Instance.ClearAccessory(GetAccessoryKey(_accessories[index], index));
            _selectedAccessories.Remove(index);
        }

        int loaded = 0;
        for (int i = 0; i < _accessories.Count; i++)
        {
            var signature = ExtractAccessorySignature(_accessories[i]);
            if (string.IsNullOrEmpty(signature) || !signatures.Contains(signature))
                continue;

            _selectedAccessories.Add(i);
            CharacterLoader.Instance.LoadAccessory(GetAccessoryKey(_accessories[i], i), _accessories[i]);
            loaded++;
        }

        _autoLoadedAccessoryBodyKey = bodyKey;
        _autoLoadedAccessorySignatureKey = signatureKey;
    }

    IEnumerator AutoLoadCoordinateAccessoriesForCurrentBodyAsync(int generation, HashSet<string> slots = null)
    {
        if (_selectedBody < 0 || _selectedBody >= _bodies.Count || CharacterLoader.Instance == null)
            yield break;

        var signatures = ExtractCoordinateAccessorySignatures(_bodies[_selectedBody], slots);
        var bodyKey = _bodies[_selectedBody].BundleName ?? _selectedBody.ToString();
        var signatureKey = (slots == null ? "all" : string.Join(",", slots.OrderBy(s => s))) + ":" + string.Join(",", signatures.OrderBy(s => s));
        if (signatures.Count > 0 && _autoLoadedAccessoryBodyKey == bodyKey && _autoLoadedAccessorySignatureKey == signatureKey)
            yield break;

        if (signatures.Count == 0)
        {
            if (slots == null || slots.Overlaps(GetHeadFaceAccessorySlots()))
                yield return AutoLoadHeadAccessoriesForCurrentBodyAsync(generation);
            yield break;
        }

        var clearSlots = slots ?? new HashSet<string>(signatures.Select(GetAccessorySlotFromSignature).Where(s => !string.IsNullOrEmpty(s)));
        var previouslySelected = _selectedAccessories
            .Where(i => i >= 0 && i < _accessories.Count && clearSlots.Contains(GetAccessorySlotPrefix(_accessories[i])))
            .ToList();

        foreach (var index in previouslySelected)
        {
            if (generation != _partsLoadGeneration) yield break;
            CharacterLoader.Instance.ClearAccessory(GetAccessoryKey(_accessories[index], index));
            _selectedAccessories.Remove(index);
            yield return null;
        }

        for (int i = 0; i < _accessories.Count; i++)
        {
            if (generation != _partsLoadGeneration) yield break;
            var signature = ExtractAccessorySignature(_accessories[i]);
            if (string.IsNullOrEmpty(signature) || !signatures.Contains(signature))
                continue;

            _selectedAccessories.Add(i);
            CharacterLoader.Instance.LoadAccessory(GetAccessoryKey(_accessories[i], i), _accessories[i]);
            yield return null;
        }

        _autoLoadedAccessoryBodyKey = bodyKey;
        _autoLoadedAccessorySignatureKey = signatureKey;
    }

    void AutoLoadHairAccessoriesForCurrentHair()
    {
        if (_selectedHair < 0 || _selectedHair >= _hairs.Count || CharacterLoader.Instance == null)
            return;

        var hairCode = ExtractHairAccessoryCode(_hairs[_selectedHair]);
        if (string.IsNullOrEmpty(hairCode))
            return;

        var previouslySelectedHairAccessories = _selectedAccessories
            .Where(i => i >= 0 && i < _accessories.Count && GetAccessorySlotPrefix(_accessories[i]) == "4")
            .ToList();

        foreach (var index in previouslySelectedHairAccessories)
        {
            CharacterLoader.Instance.ClearAccessory(GetAccessoryKey(_accessories[index], index));
            _selectedAccessories.Remove(index);
        }

        for (int i = 0; i < _accessories.Count; i++)
        {
            if (GetAccessorySlotPrefix(_accessories[i]) != "4")
                continue;

            if (ExtractAccessoryCode(_accessories[i]) != hairCode)
                continue;

            _selectedAccessories.Add(i);
            CharacterLoader.Instance.LoadAccessory(GetAccessoryKey(_accessories[i], i), _accessories[i]);
        }
    }

    IEnumerator AutoLoadHairAccessoriesForCurrentHairAsync(int generation)
    {
        if (_selectedHair < 0 || _selectedHair >= _hairs.Count || CharacterLoader.Instance == null)
            yield break;

        var hairCode = ExtractHairAccessoryCode(_hairs[_selectedHair]);
        var previouslySelectedHairAccessories = _selectedAccessories
            .Where(i => i >= 0 && i < _accessories.Count && GetAccessorySlotPrefix(_accessories[i]) == "4")
            .ToList();

        foreach (var index in previouslySelectedHairAccessories)
        {
            if (generation != _partsLoadGeneration) yield break;
            CharacterLoader.Instance.ClearAccessory(GetAccessoryKey(_accessories[index], index));
            _selectedAccessories.Remove(index);
            yield return null;
        }

        if (string.IsNullOrEmpty(hairCode))
        {
            // 00000 means this hairstyle has no hair-specific accessory. In
            // game coordinates the hat/head decorations then come from the
            // current dress (for example hair 18_025_00000 + dress 2220 uses
            // m_acce_02220_18anim_00_18). The old early-exit made these
            // hairstyles appear to have lost their headwear.
            Debug.Log($"[UI] Hair accessory auto-load: code=00000, falling back to current body head accessories, " +
                      $"hair={GetShortName(_hairs[_selectedHair])}");
            CharacterLoader.Instance.AccessoryVisible = true;
            _accessoryVisible = true;
            yield return AutoLoadCoordinateAccessoriesForCurrentBodyAsync(
                generation,
                GetHeadFaceAccessorySlots());
            yield break;
        }

        var matched = 0;
        for (int i = 0; i < _accessories.Count; i++)
        {
            if (generation != _partsLoadGeneration) yield break;
            if (GetAccessorySlotPrefix(_accessories[i]) != "4")
                continue;

            if (ExtractAccessoryCode(_accessories[i]) != hairCode)
                continue;

            _selectedAccessories.Add(i);
            yield return CharacterLoader.Instance.PrefetchPartAsync(_accessories[i]);
            if (generation != _partsLoadGeneration) yield break;
            CharacterLoader.Instance.LoadAccessory(GetAccessoryKey(_accessories[i], i), _accessories[i]);
            CharacterLoader.Instance.AccessoryVisible = true;
            _accessoryVisible = true;
            matched++;
            yield return null;
        }

        Debug.Log($"[UI] Hair accessory auto-load: code={hairCode}, externalMatches={matched}, " +
                  $"embeddedHandledByHair=true, hair={GetShortName(_hairs[_selectedHair])}");
    }

    IEnumerator AutoLoadHeadAccessoriesForCurrentBodyAsync(int generation)
    {
        if (_selectedBody < 0 || _selectedBody >= _bodies.Count || CharacterLoader.Instance == null)
            yield break;

        var dressId = ExtractDressId(_bodies[_selectedBody]);
        if (string.IsNullOrEmpty(dressId))
            yield break;

        var bodyKey = _bodies[_selectedBody].BundleName ?? _selectedBody.ToString();
        var signatureKey = "headface:" + dressId;
        if (_autoLoadedAccessoryBodyKey == bodyKey && _autoLoadedAccessorySignatureKey == signatureKey)
            yield break;

        var headFaceSlots = GetHeadFaceAccessorySlots();
        var previouslySelected = _selectedAccessories
            .Where(i => i >= 0 && i < _accessories.Count && headFaceSlots.Contains(GetAccessorySlotPrefix(_accessories[i])))
            .ToList();

        foreach (var index in previouslySelected)
        {
            if (generation != _partsLoadGeneration) yield break;
            CharacterLoader.Instance.ClearAccessory(GetAccessoryKey(_accessories[index], index));
            _selectedAccessories.Remove(index);
            yield return null;
        }

        for (int i = 0; i < _accessories.Count; i++)
        {
            if (generation != _partsLoadGeneration) yield break;
            if (!headFaceSlots.Contains(GetAccessorySlotPrefix(_accessories[i])))
                continue;

            if (ExtractAccessoryDressId(_accessories[i]) != dressId)
                continue;

            _selectedAccessories.Add(i);
            yield return CharacterLoader.Instance.PrefetchPartAsync(_accessories[i]);
            if (generation != _partsLoadGeneration) yield break;
            CharacterLoader.Instance.LoadAccessory(GetAccessoryKey(_accessories[i], i), _accessories[i]);
            yield return null;
        }

        _autoLoadedAccessoryBodyKey = bodyKey;
        _autoLoadedAccessorySignatureKey = signatureKey;
    }

    static HashSet<string> GetHeadFaceAccessorySlots()
    {
        return new HashSet<string> { "0", "1", "3", "8" };
    }

    static HashSet<string> ExtractCoordinateAccessorySignatures(CharacterDatabase.BundleEntry entry, HashSet<string> slots)
    {
        var result = new HashSet<string>();
        if (entry == null) return result;

        void Scan(string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            foreach (Match m in Regex.Matches(value, @"(?<!\d)(\d{5}_[a-z0-9]+_(?:00|r\d+|l\d+)_\d{2})(?![a-z0-9])", RegexOptions.IgnoreCase))
            {
                var signature = m.Groups[1].Value.ToLowerInvariant();
                var slot = GetAccessorySlotFromSignature(signature);
                if (slots != null && !slots.Contains(slot))
                    continue;
                result.Add(signature);
            }
        }

        if (entry.containers != null)
            foreach (var c in entry.containers)
                Scan(c);

        if (entry.assets != null)
            foreach (var asset in entry.assets)
                Scan(asset?.name);

        return result;
    }

    static string ExtractAccessorySignature(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null) return null;

        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
            {
                var signature = ExtractAccessorySignature(c);
                if (!string.IsNullOrEmpty(signature)) return signature;
            }
        }

        return ExtractAccessorySignature(entry.file);
    }

    static string ExtractAccessorySignature(string value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        var m = Regex.Match(value, @"m_acce_(\d{5}_[a-z0-9]+_(?:00|r\d+|l\d+)_\d{2})", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value.ToLowerInvariant() : null;
    }

    static string GetAccessorySlotFromSignature(string signature)
    {
        return string.IsNullOrEmpty(signature) ? null : signature.Substring(0, 1);
    }

    static string ExtractDressId(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null) return null;

        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
            {
                var m = Regex.Match(c, @"m_dress_(\d+)_", RegexOptions.IgnoreCase);
                if (m.Success) return TrimLeadingZeros(m.Groups[1].Value);
            }
        }

        if (!string.IsNullOrEmpty(entry.file))
        {
            var m = Regex.Match(entry.file, @"m_dress_(\d+)_", RegexOptions.IgnoreCase);
            if (m.Success) return TrimLeadingZeros(m.Groups[1].Value);
        }

        return null;
    }

    static string ExtractHairAccessoryCode(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null) return null;

        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
            {
                var code = ExtractHairAccessoryCode(c);
                if (!string.IsNullOrEmpty(code)) return code;
            }
        }

        return ExtractHairAccessoryCode(entry.file);
    }

    static string ExtractHairAccessoryCode(string value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        var m = Regex.Match(value, @"m_hair_\d+_\d+_(\d+)", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        var code = m.Groups[1].Value;
        return TrimLeadingZeros(code) == "0" ? null : code;
    }

    static string GetAccessorySlotPrefix(CharacterDatabase.BundleEntry entry)
    {
        var code = ExtractAccessoryCode(entry);
        if (string.IsNullOrEmpty(code)) return null;
        return code.Substring(0, 1);
    }

    static string ExtractAccessoryDressId(CharacterDatabase.BundleEntry entry)
    {
        var code = ExtractAccessoryCode(entry);
        if (string.IsNullOrEmpty(code) || code.Length < 2)
            return null;

        return TrimLeadingZeros(code.Substring(1));
    }

    static string TrimLeadingZeros(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var trimmed = value.TrimStart('0');
        return trimmed.Length > 0 ? trimmed : "0";
    }

    static string ExtractAccessoryCode(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null) return null;
        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
            {
                var m = Regex.Match(c, @"m_acce_(\d+)_", RegexOptions.IgnoreCase);
                if (m.Success) return m.Groups[1].Value;
            }
        }
        if (!string.IsNullOrEmpty(entry.file))
        {
            var m = Regex.Match(entry.file, @"m_acce_(\d+)_", RegexOptions.IgnoreCase);
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }

    
    
    System.Collections.Generic.IEnumerable<CharacterDatabase.BundleEntry> GetLiveAnimationEntries()
    {
        EnsureLiveAnimationCatalog();
        return _liveAnimationEntries;
    }

    void EnsureLiveAnimationCatalog()
    {
        if (_liveAnimationCatalogReady)
            return;
        var db = CharacterDatabase.Instance;
        if (db == null)
            return;

        _liveAnimationEntries = db.AllEntries
            .Where(e => e.assets != null && e.assets.Any(a =>
                a != null && a.type == "AnimationClip" && IsLiveBodyAnimationClip(a.name)))
            .ToList();
        AddKnownLiveAnimation(_liveAnimationEntries,
            "QMBZICCZPBSFEOK47R2ASUXF64", "019_FuySOS", "019_fuysos.anim");
        _liveAnimationCatalogReady = true;
    }

    private void RefreshParts()
    {
        var db = CharacterDatabase.Instance;
        if (db == null) return;

        _heads = db.GetHeads(_selectedChar)
            .Where(e => e.containers != null && e.containers.Any(c => c.ToLower().EndsWith(".prefab")))
            .ToList();

        _hairs = db.GetHairs(_selectedChar)
            .Where(e => e.containers != null && e.containers.Any(c => c.ToLower().EndsWith(".prefab")))
            .ToList();

        _bodies = db.GetDresses(_selectedChar)
            .Where(e => e.containers != null && e.containers.Any(c => c.ToLower().EndsWith(".prefab")))
            .ToList();

        _accessories = db.GetAccessories(_selectedChar)
            .Where(e => e.containers != null && e.containers.Any(c => c.ToLower().EndsWith(".prefab")))
            .OrderBy(GetAccessorySortKey)
            .ToList();

        // Full-catalog Live scan is expensive (130k+ entries). Defer until Anim tab needs it.
        _liveAnimationEntries.Clear();
        _liveAnimationCatalogReady = false;
        _animationDurationTab = 0; _animScroll = Vector2.zero;
        // Defer expensive scene catalog + costume master/body-preview build until needed.
        // Building all game scenes + master map on every character click freezes the Editor.

        _expressionScroll = Vector2.zero;
        _selectedHair = -1;
        _selectedBody = -1;
        _equippedCostumeSet = null;
        _incompleteCostumes.Clear();
        _selectedAccessories.Clear();
        _autoLoadedAccessoryBodyKey = "";
        _autoLoadedAccessorySignatureKey = "";
        SetWardrobeTab(2);
        _playingAnim = "";
        _playingAnimLength = 0f;
        _playingAnimHuman = false;
        _animationSearch = "";
        _hairVisible = true;
        _bodyVisible = true;
        _accessoryVisible = true;
        _bodyPreviewLinks.Clear();
        _bodySourceTab = 0; // default to raw body list; preview links built when Body preview tab is opened

        // Stop any previous part job through the shared cancellation path. It
        // restores CharacterLoader's suspended physics-refresh counter before
        // stopping the coroutine; stopping it directly can leave the loader in
        // a permanently suspended state after rapid character switching.
        CancelDefaultPartLoad();
        if (AutoLoadDefaultPartsOnCharacterSwitch)
            _defaultPartLoader = StartCoroutine(LoadDefaultPartsForCharacter(_partsLoadGeneration));
    }

    void EnsureBodyPreviewReady()
    {
        if (_bodyPreviewLinks.Count > 0 || string.IsNullOrEmpty(_selectedChar))
            return;
        BuildBodyPreviewLinks();
        if (_bodyPreviewLinks.Count > 0)
            _bodySourceTab = 1;
    }

    IEnumerator DelayedClassifyAnimations()
    {
        // Let the animation panel paint before building the shared catalog.
        yield return null;
        yield return ClassifyAnimations();
    }

    void CancelDefaultPartLoad()
    {
        CancelOutfitPrefetch();
        _partsLoadGeneration++;
        if (_defaultPartLoader != null)
        {
            // LoadDefaultPartsForCharacter suspends the expensive physics rebuild
            // while body/head/hair are loading.  Unity does not reliably run the
            // iterator finally block when StopCoroutine is used, so an interrupted
            // character switch can leave CharacterLoader permanently suspended.
            CharacterLoader.Instance?.ResumeSpringPhysicsRefresh();
            StopCoroutine(_defaultPartLoader);
            _defaultPartLoader = null;
        }
        if (_manualPartLoader != null)
        {
            CancelOutfitPrefetch();
            CharacterLoader.Instance?.ResumeSpringPhysicsRefresh();
            StopCoroutine(_manualPartLoader);
            _manualPartLoader = null;
        }
    }

    void StartManualPartLoad(IEnumerator routine)
    {
        if (routine == null)
            return;
        if (_manualPartLoader != null)
        {
            CharacterLoader.Instance?.ResumeSpringPhysicsRefresh();
            StopCoroutine(_manualPartLoader);
        }
        _manualPartLoader = StartCoroutine(routine);
    }

    IEnumerator LoadBodyManualAsync(int index)
    {
        var loader = CharacterLoader.Instance;
        if (loader == null || index < 0 || index >= _bodies.Count)
            yield break;

        var generation = _partsLoadGeneration;
        loader.SuspendSpringPhysicsRefresh();
        try
        {
            yield return null;
            if (generation != _partsLoadGeneration) yield break;
            yield return loader.PrefetchPartAsync(_bodies[index]);
            if (generation != _partsLoadGeneration) yield break;
            if (!loader.IsPartPrefetched(_bodies[index]))
            {
                ShowExportToast("服装资源不可用，未更换", false);
                yield break;
            }
            loader.LoadBody(_bodies[index]);
            _equippedCostumeSet = null;
            _selectedBody = index;
            loader.BodyVisible = true;
            yield return null;
            if (generation != _partsLoadGeneration) yield break;
            // Body clicks cancel the character auto-load coroutine. If head never
            // landed, finish loading the character's default head.
            if (loader.CurrentHead == null && _heads.Count > 0)
            {
                yield return loader.PrefetchPartAsync(_heads[0]);
                if (generation != _partsLoadGeneration) yield break;
                loader.LoadHead(_heads[0]);
                loader.HeadVisible = true;
                yield return null;
                if (generation != _partsLoadGeneration) yield break;
            }
            if (AutoLoadCoordinateAccessoriesOnCharacterSwitch)
                yield return AutoLoadCoordinateAccessoriesForCurrentBodyAsync(generation);
        }
        finally
        {
            loader.ResumeSpringPhysicsRefresh();
            if (_manualPartLoader != null)
                _manualPartLoader = null;
        }
    }

    IEnumerator LoadHairManualAsync(int index)
    {
        var loader = CharacterLoader.Instance;
        if (loader == null || index < 0 || index >= _hairs.Count)
            yield break;

        var generation = _partsLoadGeneration;
        loader.SuspendSpringPhysicsRefresh();
        try
        {
            yield return null;
            if (generation != _partsLoadGeneration) yield break;
            yield return loader.PrefetchPartAsync(_hairs[index]);
            if (generation != _partsLoadGeneration) yield break;
            loader.LoadHair(_hairs[index]);
            loader.HairVisible = true;
            yield return null;
            if (generation != _partsLoadGeneration) yield break;
            if (AutoLoadHairAccessoriesOnCharacterSwitch)
                yield return AutoLoadHairAccessoriesForCurrentHairAsync(generation);
        }
        finally
        {
            loader.ResumeSpringPhysicsRefresh();
            if (_manualPartLoader != null)
                _manualPartLoader = null;
        }
    }

    IEnumerator LoadAccessoryManualAsync(string key, int index)
    {
        var loader = CharacterLoader.Instance;
        if (loader == null || index < 0 || index >= _accessories.Count)
            yield break;

        var generation = _partsLoadGeneration;
        yield return null;
        if (generation != _partsLoadGeneration) yield break;
        yield return loader.PrefetchPartAsync(_accessories[index]);
        if (generation != _partsLoadGeneration) yield break;
        loader.LoadAccessory(key, _accessories[index]);
        loader.AccessoryVisible = true;
        _manualPartLoader = null;
    }

    IEnumerator LoadDefaultPartsForCharacter(int generation)
    {
        var loader = CharacterLoader.Instance;
        if (loader == null)
        {
            Debug.LogError("[UI] Auto-load aborted: CharacterLoader.Instance is null");
            yield return null;
            if (generation == _partsLoadGeneration) _defaultPartLoader = null;
            yield break;
        }

        Debug.Log($"[UI] Auto-load start char={_selectedChar} bodies={_bodies.Count} heads={_heads.Count} hairs={_hairs.Count}");
        _outfitLoadStatus = "正在准备角色套装";
        loader.SuspendSpringPhysicsRefresh();
        try
        {
            yield return null;
            if (generation != _partsLoadGeneration) yield break;
            if (_selectedChar == "91")
            {
                // CostumeResource 0 supplies the Producer's default body.
                // This character has one head and hair and no wardrobe sets.
                var body = FindExactPartIndex(_bodies, "m_dress_0000_91pmdl_00.prefab");
                var hair = FindExactPartIndex(_hairs, "m_hair_91_001_00000.prefab");
                var head = FindExactPartIndex(_heads, "m_head_91.prefab");
                string error = null;
                if (body < 0 || hair < 0 || head < 0)
                    error = "制作人的默认角色部件不完整";
                else
                    yield return EquipPlannedCostumeAsync(new CostumeSetLoadPlan { body = body, hair = hair, head = head },
                        generation, replaceCharacter: true, result => error = result);
                if (generation != _partsLoadGeneration) yield break;
                if (error == null)
                    loader.FrameModelForViewer("AutoLoadProducer");
                else
                {
                    loader.PrepareCharacterReplacement();
                    ShowExportToast(error, false);
                }
                yield break;
            }
            string skipped = null;
            for (var index = 0; index < _bodies.Count; index++)
            {
                if (!TryPlanCostumeSet(index, out var plan, out _)) continue;
                string error = null;
                yield return EquipPlannedCostumeAsync(plan, generation, replaceCharacter: true, result => error = result);
                if (generation != _partsLoadGeneration) yield break;
                if (error != null)
                {
                    skipped ??= error;
                    continue;
                }
                loader.FrameModelForViewer("AutoLoadCostumeSet");
                Debug.Log($"[UI] Auto-load finished char={_selectedChar} set={plan.set.setId} body={plan.set.bodyPrefab}");
                if (skipped != null)
                    ShowExportToast($"{skipped}；已改为完整套装 {plan.set.setId}", false);
                yield break;
            }
            // A different character or a partial outfit must never appear
            // under this character's card as if its game set had loaded.
            loader.PrepareCharacterReplacement();
            ShowExportToast(skipped ?? "该角色没有可完整加载的已收录套装，可手动选择部件", false);
            Debug.LogWarning($"[UI] Auto-load no complete set char={_selectedChar}: {skipped}");
        }
        finally
        {
            CancelOutfitPrefetch();
            loader.ResumeSpringPhysicsRefresh();
            if (generation == _partsLoadGeneration) _defaultPartLoader = null;
        }
    }
}
