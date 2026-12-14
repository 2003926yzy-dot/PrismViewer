using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

public sealed partial class ViewerUI
{
    const int SceneMvTab = 5, ScenePartsTab = 7;
    const string ScenePositionPreset = "4YCZLGSJDILDKSX6EDH6ALNXKA";

    static readonly Dictionary<string, (string File, string Label)> ScenePartNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["2ILIZWHMFEMWJUAC43V5XCPN2E"] = ("stage_005prop_stairs.prefab", "楼梯"),
        ["2UWXMUFLYWL2OXBVTVP3QLAS5I"] = ("stage_005center.prefab", "中央舞台部件"),
        ["7HOBBVEXBGFEYYJR3K7XIKNBYE"] = ("stage_005sidel.prefab", "左侧舞台部件"),
        ["AZG6UZAD5OZ4KRE57VQPI426V4"] = ("stage_005prop_floor_light_mainstage.prefab", "主舞台地灯"),
        ["EC2NDKPVA3F4S3PQ4ECOXL3NDE"] = ("stage_005prop_trussa_low.prefab", "桁架"),
        ["GMTACEHQXRGABLXQEBRI7LCE7U"] = ("stage_005fence_01.prefab", "围栏"),
        ["H2LIU4FZUIT6A2Z2IL7KIUT2PE"] = ("stage_005prop_floor_light_runway.prefab", "走道地灯"),
        ["HHJJ57SGGN2WJ7RJJUNU3X5DGY"] = ("stage_005prop_speaker.prefab", "音箱"),
        ["JUBJ22YTTD4LZWICM5XSSGWL2I"] = ("stage_005monitor.prefab", "监视屏"),
        ["P4EMS76MM6UORB56Q5OPTAICPM"] = ("stage_005main.prefab", "主舞台部件"),
        ["SRMCCQHTW4MX6JRKU65TF5XTLE"] = ("stage_005sider.prefab", "右侧舞台部件"),
        ["VZEJZMT4HW7XSOZYVVKUBV3Z7M"] = ("stage_005dome.prefab", "穹顶"),
    };

    int _scenePage;
    enum MvSource { Home, Live, Local }
    MvSource _mvSource;
    string _sceneSearch = "", _sceneFilterCacheSearch;
    string _liveSearch = "", _homeSearch = "";
    string _localMvFile = "";
    bool _playableLiveOnly;
    bool _mvFollowFocal = true;
    bool _mvCameraOpen, _homeEnvironmentOpen, _homeDecorOpen;
    string _mvWidth = PrismMvCameraSettings.DefaultWidth.ToString(CultureInfo.InvariantCulture);
    string _mvHeight = PrismMvCameraSettings.DefaultHeight.ToString(CultureInfo.InvariantCulture);
    string _mvFocal = "50", _mvZoom = "100", _mvCameraStatus;
    Vector2 _liveScroll;
    List<CharacterDatabase.BundleEntry> _sceneModels;
    readonly List<CharacterDatabase.BundleEntry> _filteredSceneModels = new();
    GUIStyle _sceneStatusStyle;

    bool IsSceneMvTab => _rightTab == SceneMvTab;
    static bool IsSceneTab(int tab) => tab is SceneMvTab or ScenePartsTab;
    GUIStyle SceneStatusStyle => _sceneStatusStyle ??= new GUIStyle(_smallStyle) { wordWrap = true };

    void SetWardrobeTab(int tab)
    {
        if (_rightTab == tab) return;
        var leavingScene = IsSceneTab(_rightTab);
        var enteringScene = IsSceneTab(tab);
        if (leavingScene || enteringScene)
        {
            if (_exportBusy || FbxExporter.IsExportBusy) return;
            if (enteringScene && !leavingScene)
            {
                AnimationPlayer.Instance?.Stop();
                _playingAnim = "";
            }
            CharacterLoader.Instance?.ClearScene();
        }
        _rightTab = tab;
    }

    void DrawSceneMv(float width, CharacterLoader loader)
    {
        var selectedSource = _mvSource;
        GUILayout.BeginHorizontal();
        if (MvSourceButton("主界面", MvSource.Home)) _mvSource = MvSource.Home;
        if (MvSourceButton("Live", MvSource.Live)) _mvSource = MvSource.Live;
        if (MvSourceButton("本地演出包", MvSource.Local)) _mvSource = MvSource.Local;
        GUILayout.EndHorizontal();
        if (_mvSource != selectedSource)
        {
            _liveScroll = Vector2.zero;
            GUI.FocusControl(null);
        }

        var enabled = GUI.enabled;
        var busy = IsCharacterLoadPending || _exportBusy || FbxExporter.IsExportBusy;
        var recorder = loader?.MvRecorder;
        if (_mvSource != MvSource.Local)
        {
            var home = _mvSource == MvSource.Home;
            var before = home ? _homeSearch : _liveSearch;
            GUILayout.BeginHorizontal();
            var query = WorkspaceSearch(home ? "搜索场景或出演角色" : "搜索曲名或编号", "MvCatalogSearch", before);
            var playableOnly = _playableLiveOnly;
            if (!home) playableOnly = GUILayout.Toggle(_playableLiveOnly, "仅可预览", _toggleStyle, GUILayout.Width(84));
            GUILayout.EndHorizontal();
            if (query != before || playableOnly != _playableLiveOnly) _liveScroll = Vector2.zero;
            if (home) _homeSearch = query;
            else _liveSearch = query;
            _playableLiveOnly = playableOnly;
        }

        if (loader?.IsLivePreview == true || recorder?.IsBusy == true || recorder?.LastVideo != null)
        {
            GUILayout.Space(6);
            DrawMvRecordingActions(loader, busy, recorder);
        }
        GUILayout.Space(6);
        var innerWidth = Mathf.Max(1f, width - 22f);
        _liveScroll = GUILayout.BeginScrollView(_liveScroll, false, true);
        GUILayout.BeginVertical(GUILayout.Width(innerWidth), GUILayout.ExpandWidth(false));
        if (_mvSource == MvSource.Local)
            DrawLocalMv(loader, busy);
        if (!string.IsNullOrEmpty(recorder?.Status))
            GUILayout.Label(recorder.Status, SceneStatusStyle);
        DrawMvOutput(loader, busy, recorder, innerWidth);
        if (!string.IsNullOrWhiteSpace(loader?.SosVideoStatus))
            GUILayout.Label(loader.SosVideoStatus, SceneStatusStyle);
        if (_mvSource != MvSource.Local)
            DrawMvCatalog(loader, busy, innerWidth);
        GUILayout.EndVertical();
        GUILayout.EndScrollView();
        GUI.enabled = enabled;
    }

    bool MvSourceButton(string label, MvSource source) =>
        GUILayout.Button(label, _mvSource == source ? _segmentSelectedStyle : _segmentStyle,
            GUILayout.Height(32), GUILayout.ExpandWidth(true));

    void DrawLocalMv(CharacterLoader loader, bool busy)
    {
        var enabled = GUI.enabled;
        var localOpen = loader?.IsLocalMvPreview == true;
        GUILayout.Label("Windows Unity 演出包路径", _workspaceSection, GUILayout.Height(23));
        GUILayout.BeginHorizontal();
        _localMvFile = WorkspaceSearch("输入或粘贴演出包路径", "LocalMvPath", _localMvFile);
        GUI.enabled = enabled && !busy && (localOpen || loader?.CanOpenLocalMv == true && !string.IsNullOrWhiteSpace(_localMvFile));
        if (GUILayout.Button(localOpen ? "停止" : "打开", _primaryBtnStyle, GUILayout.Width(76), GUILayout.Height(32)))
        {
            if (localOpen) loader.ToggleSosStageVideo();
            else loader.OpenLocalMv(_localMvFile);
        }
        GUI.enabled = enabled;
        GUILayout.EndHorizontal();
        GUILayout.Space(8);
    }

    void DrawMvRecordingActions(CharacterLoader loader, bool busy, PrismMvRecorder recorder)
    {
        var enabled = GUI.enabled;
        var recording = recorder?.ControlsPlayback == true;
        GUILayout.BeginHorizontal();
        GUI.enabled = enabled && (recording || !busy && recorder?.IsBusy != true && loader?.CanRecordMv == true);
        if (GUILayout.Button(recording ? "停止并保存" : $"录制 MP4 · {PrismMvRecorder.FrameRate} fps", _primaryBtnStyle, GUILayout.Height(31)))
        {
            if (recording) recorder.Stop();
            else loader.StartMvRecording(Path.Combine(FbxExporter.OutputFolder, "MV录制"));
        }
        GUI.enabled = enabled && !busy && loader?.CanExportCatalogMv == true;
        if (GUILayout.Button(_exportBusy ? $"正在导出 {FbxExporter.Progress01 * 100:0}%" : "导出 MV 全场景",
            _segmentStyle, GUILayout.Height(31)))
            QueueExport(FbxExporter.ExportCatalogMvRoutine(loader, FbxExporter.IncludeAnimation));
        GUI.enabled = enabled;
        if (recorder?.LastVideo != null && GUILayout.Button("打开目录", _segmentStyle, GUILayout.Width(76), GUILayout.Height(31)))
            Application.OpenURL(Path.GetDirectoryName(recorder.LastVideo));
        GUILayout.EndHorizontal();
    }

    void DrawMvOutput(CharacterLoader loader, bool busy, PrismMvRecorder recorder, float width)
    {
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("镜头与输出", _mvCameraOpen ? _workspaceDisclosureOpen : _segmentStyle, GUILayout.Height(29)))
            _mvCameraOpen = !_mvCameraOpen;
        var hasHomeEnvironment = loader?.HomeEnvironment?.HasWeather == true;
        if (!hasHomeEnvironment) _homeDecorOpen = false;
        if (hasHomeEnvironment && GUILayout.Button("窗外与布置", _homeEnvironmentOpen ? _workspaceDisclosureOpen : _segmentStyle, GUILayout.Height(29)))
            _homeEnvironmentOpen = !_homeEnvironmentOpen;
        GUILayout.EndHorizontal();
        if (_mvCameraOpen) DrawMvCameraSettings(loader, busy || recorder?.ControlsPlayback == true);
        if (hasHomeEnvironment && _homeEnvironmentOpen)
            DrawHomeEnvironment(loader, busy || recorder?.IsBusy == true, width);
        GUILayout.Space(8);
    }

    void DrawMvCatalog(CharacterLoader loader, bool busy, float width)
    {
        var homeSelected = _mvSource == MvSource.Home;
        var needle = (homeSelected ? _homeSearch : _liveSearch).Trim();
        var enabled = GUI.enabled;
        var canStart = loader != null && !loader.IsLivePreview && !loader.IsSceneLoadPending && !busy;
        var count = 0;
        if (homeSelected)
        {
            foreach (var home in PrismHomeMvCatalog.Scenes)
            {
                if (home.Key.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0 &&
                    home.Label.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0 &&
                    home.Cast.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var active = loader?.ActiveLiveKey == home.Key;
                var title = home.Label.Replace("主界面待机 · ", "").Replace("主界面休息室", "休息室");
                if (DrawMvRow(title, home.Cast, true, active, enabled && !busy && (active || loader?.CanOpenHomeMv == true), width))
                    loader.ToggleHomeMv(home);
                count++;
            }
        }
        else
        {
            if (loader?.CanUseLivePerformer != true)
                GUILayout.Label(IsCharacterLoadPending ? "正在加载角色…" : "选择角色后可预览 Live", SceneStatusStyle);
            foreach (var row in PrismLiveCatalog.Rows)
            {
                var preview = row.IsSos || row.IsSolo;
                if (_playableLiveOnly && !preview ||
                    row.key.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0 &&
                    row.Label.IndexOf(needle, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var active = loader?.ActiveLiveKey == row.key;
                if (DrawMvRow(row.Label, row.Availability, preview, active,
                    enabled && !busy && (active || preview && canStart && loader.CanPlayLive(row)), width))
                    loader.ToggleLivePreview(row);
                count++;
            }
        }
        if (count == 0) GUILayout.Label("没有匹配的演出", _smallStyle);
    }

    bool DrawMvRow(string title, string details, bool showAction, bool active, bool canPlay, float width)
    {
        var textWidth = Mathf.Max(1f, width - (showAction ? 84f : 22f));
        var detailHeight = Mathf.Max(19f, SceneStatusStyle.CalcHeight(new GUIContent(details), textWidth));
        var rect = GUILayoutUtility.GetRect(0f, 28f + detailHeight, GUILayout.ExpandWidth(true));
        var clicked = false;
        if (showAction)
        {
            var enabled = GUI.enabled;
            GUI.enabled = canPlay;
            clicked = GUI.Button(rect, GUIContent.none, active ? _workspaceSelectedRow : _workspaceListRow);
            GUI.Label(new Rect(rect.xMax - 65f, rect.y, 55f, rect.height), active ? "停止" : "预览", _workspaceRowAction);
            GUI.enabled = enabled;
        }
        GUI.Label(new Rect(rect.x + 9f, rect.y + 2f, textWidth, 23f), title, _workspaceClippedLabel);
        GUI.Label(new Rect(rect.x + 9f, rect.y + 25f, textWidth, detailHeight), details, SceneStatusStyle);
        DrawUiRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), WorkspaceLine);
        return clicked;
    }

    void DrawHomeEnvironment(CharacterLoader loader, bool busy, float width)
    {
        var scene = loader?.HomeEnvironment;
        if (scene?.HasWeather != true)
        {
            _homeDecorOpen = false;
            return;
        }

        var enabled = GUI.enabled;
        GUI.enabled = enabled && !busy;
        var columns = Mathf.Clamp(Mathf.FloorToInt((width - 62f) / 56f), 1, 7);
        var hours = PrismHomeEnvironment.Hours;
        var hour = DrawHomeChoices("窗外时段", hours.Length, i => hours[i].Label, scene.Hour, columns, width);
        if (hour >= 0) loader.SetHomeEnvironment(hour, 0, scene.Season, scene.Decoration);
        var weather = scene.WeatherOptions;
        var weatherIndex = DrawHomeChoices("窗外天气", weather.Length, i => weather[i].Label, scene.Weather, columns, width);
        if (weatherIndex >= 0)
            loader.SetHomeEnvironment(scene.Hour == 0 ? PrismHomeEnvironment.Noon : scene.Hour, weatherIndex, scene.Season, scene.Decoration);
        var seasons = PrismHomeEnvironment.Seasons;
        GUI.enabled = enabled && !busy && !scene.IsSnowing;
        var season = DrawHomeChoices("窗外季节", seasons.Length, i => seasons[i].Label, scene.IsSnowing ? 3 : scene.Season, columns, width);
        if (season >= 0) loader.SetHomeEnvironment(scene.Hour, scene.Weather, season, scene.Decoration);
        GUI.enabled = enabled && !busy;
        GUILayout.BeginHorizontal();
        GUILayout.Label("室内布置", _smallStyle, GUILayout.Width(54));
        if (GUILayout.Button(scene.Decorations[scene.Decoration].Label + (_homeDecorOpen ? "  ▴" : "  ▾"), _segmentStyle, GUILayout.Height(27)))
            _homeDecorOpen = !_homeDecorOpen;
        GUILayout.EndHorizontal();

        if (_homeDecorOpen)
        {
            var options = scene.Decorations;
            var decorColumns = Mathf.Max(1, Mathf.FloorToInt((width - 62f) / 101f));
            var selected = DrawHomeChoices("", options.Length, i => options[i].Label, scene.Decoration, decorColumns, width);
            if (selected >= 0)
            {
                loader.SetHomeEnvironment(scene.Hour, scene.Weather, scene.Season, selected);
                _homeDecorOpen = false;
            }
        }

        GUI.enabled = enabled;
    }

    int DrawHomeChoices(string title, int count, Func<int, string> label, int selected, int columns, float width)
    {
        var result = -1;
        var buttonWidth = Mathf.Max(1f, Mathf.Floor((width - 62f) / columns) - 5f);
        for (var start = 0; start < count; start += columns)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(start == 0 ? title : "", _smallStyle, GUILayout.Width(54), GUILayout.Height(27));
            for (var i = start; i < Math.Min(start + columns, count); i++)
                if (GUILayout.Button(label(i), selected == i ? _boxStyle : _segmentStyle, GUILayout.Width(buttonWidth), GUILayout.Height(27)) &&
                    selected != i)
                    result = i;
            GUILayout.EndHorizontal();
        }
        return result;
    }

    void DrawMvCameraSettings(CharacterLoader loader, bool busy)
    {
        var enabled = GUI.enabled;
        GUI.enabled = enabled && !busy && loader != null;

        GUILayout.BeginHorizontal();
        GUILayout.Label("视频尺寸", _smallStyle, GUILayout.Width(60));
        _mvWidth = GUILayout.TextField(_mvWidth, 5, _searchStyle, GUILayout.Width(58), GUILayout.Height(26));
        GUILayout.Label("×", _smallStyle, GUILayout.Width(14));
        _mvHeight = GUILayout.TextField(_mvHeight, 5, _searchStyle, GUILayout.Width(58), GUILayout.Height(26));
        GUILayout.Label("px", _smallStyle, GUILayout.Width(24));
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("焦距", _smallStyle, GUILayout.Width(60));
        _mvFollowFocal = GUILayout.Toggle(_mvFollowFocal, "跟随原镜头", _toggleStyle, GUILayout.Width(100));
        var entryEnabled = GUI.enabled;
        GUI.enabled = entryEnabled && !_mvFollowFocal;
        _mvFocal = GUILayout.TextField(_mvFocal, 9, _searchStyle, GUILayout.Width(58), GUILayout.Height(26));
        GUI.enabled = entryEnabled;
        GUILayout.Label("mm", _smallStyle, GUILayout.Width(26));
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("画面缩放", _smallStyle, GUILayout.Width(60));
        _mvZoom = GUILayout.TextField(_mvZoom, 6, _searchStyle, GUILayout.Width(58), GUILayout.Height(26));
        GUILayout.Label("%", _smallStyle, GUILayout.Width(24));
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("恢复原镜头", _btnStyle, GUILayout.Width(94), GUILayout.Height(26)))
        {
            loader.MvCameraSettings = default;
            Camera.main?.GetComponent<OrbitCamera>()?.SetMvFreeFly(false);
            _mvWidth = PrismMvCameraSettings.DefaultWidth.ToString(CultureInfo.InvariantCulture);
            _mvHeight = PrismMvCameraSettings.DefaultHeight.ToString(CultureInfo.InvariantCulture);
            _mvFocal = "50";
            _mvZoom = "100";
            _mvFollowFocal = true;
            _mvCameraStatus = null;
        }
        if (GUILayout.Button("应用", _primaryBtnStyle, GUILayout.Width(66), GUILayout.Height(26)))
        {
            var focal = 0f;
            if (int.TryParse(_mvWidth, out var width) && int.TryParse(_mvHeight, out var height) &&
                (_mvFollowFocal || float.TryParse(_mvFocal, NumberStyles.Float, CultureInfo.InvariantCulture, out focal) && focal > 0f) &&
                float.TryParse(_mvZoom, NumberStyles.Float, CultureInfo.InvariantCulture, out var zoom) &&
                PrismMvCameraSettings.TryCreate(width, height, focal, zoom / 100f, out var settings))
            {
                loader.MvCameraSettings = settings;
                _mvCameraStatus = $"{width} × {height} · {zoom:0.#}% · " + (_mvFollowFocal ? "跟随原焦距" : $"{focal:0.##} mm");
            }
            else _mvCameraStatus = "请检查尺寸 64–8192 px、缩放 25–400% 和焦距。";
            GUI.FocusControl(null);
        }
        GUILayout.EndHorizontal();
        GUI.enabled = enabled;

        if (_mvCameraStatus != null) GUILayout.Label(_mvCameraStatus, SceneStatusStyle);
    }

    void DrawSceneModels(float height, CharacterLoader loader)
    {
        if (_sceneModels == null)
        {
            var db = CharacterDatabase.Instance;
            if (db == null || !db.IsLoaded) return;
            _sceneModels = BuildSceneModelCatalog(db.GetGameScenes());
        }

        var enabled = GUI.enabled;
        var canLoad = loader != null && !loader.IsSceneLoadPending && !IsCharacterLoadPending &&
            !_exportBusy && !FbxExporter.IsExportBusy;
        GUILayout.BeginHorizontal();
        GUILayout.Label("搜索模型", _smallStyle, GUILayout.Width(58));
        _sceneSearch = GUILayout.TextField(_sceneSearch, _searchStyle, GUILayout.Height(26));
        GUI.enabled = enabled && loader != null && (loader.IsSceneModelPreview || loader.IsSceneLoadPending) &&
            !_exportBusy && !FbxExporter.IsExportBusy;
        if (GUILayout.Button("清除", _btnStyle, GUILayout.Width(60), GUILayout.Height(26))) loader.ClearScene();
        GUI.enabled = enabled;
        GUILayout.EndHorizontal();

        if (!string.Equals(_sceneSearch, _sceneFilterCacheSearch, StringComparison.Ordinal))
        {
            _filteredSceneModels.Clear();
            _filteredSceneModels.AddRange(_sceneModels.Where(e => SceneMatchesSearch(e, _sceneSearch) ||
                PrismAssembledStage.Find(e)?.Stage.IndexOf(_sceneSearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0));
            _sceneFilterCacheSearch = _sceneSearch;
            _scenePage = 0;
            _sceneScroll = Vector2.zero;
        }

        GUILayout.Label(loader?.SceneLoadState is null or PrismSceneLoadState.Idle
            ? "选择舞台、背景或道具模型" : loader.SceneLoadMessage, SceneStatusStyle, GUILayout.Height(36));
        var pages = Mathf.Max(1, Mathf.CeilToInt(_filteredSceneModels.Count / (float)ScenePageSize));
        GUILayout.BeginHorizontal();
        GUI.enabled = enabled && _scenePage > 0;
        if (GUILayout.Button("‹", _btnStyle, GUILayout.Width(34), GUILayout.Height(24)))
        {
            _scenePage--;
            _sceneScroll = Vector2.zero;
        }
        GUI.enabled = enabled;
        GUILayout.Label($"{_scenePage + 1} / {pages} 页 · {_filteredSceneModels.Count} 个模型", _smallStyle);
        GUI.enabled = enabled && _scenePage + 1 < pages;
        if (GUILayout.Button("›", _btnStyle, GUILayout.Width(34), GUILayout.Height(24)))
        {
            _scenePage++;
            _sceneScroll = Vector2.zero;
        }
        GUI.enabled = enabled;
        GUILayout.EndHorizontal();

        var start = _scenePage * ScenePageSize;
        var end = Mathf.Min(start + ScenePageSize, _filteredSceneModels.Count);
        _sceneScroll = GUILayout.BeginScrollView(_sceneScroll, GUILayout.Height(Mathf.Max(70, height - 104)));
        GUI.enabled = enabled && canLoad;
        for (var i = start; i < end; i++)
        {
            var entry = _filteredSceneModels[i];
            var selected = loader?.IsSceneModelPreview == true && loader.CurrentSceneBundleName == entry.BundleName;
            if (GUILayout.Button(GetSceneModelLabel(entry), selected ? _boxStyle : _btnStyle, GUILayout.Height(30)))
                loader.LoadSceneModel(entry);
        }
        GUI.enabled = enabled;
        GUILayout.EndScrollView();
    }

    static List<CharacterDatabase.BundleEntry> BuildSceneModelCatalog(IEnumerable<CharacterDatabase.BundleEntry> scenes) =>
        scenes.Where(IsSceneModelPrefab)
            .Concat(PrismAssembledStage.Catalog.Where(stage => stage.Available && stage.IsUnity).Select(stage => stage.Entry))
            .OrderBy(entry => Path.GetFileName(CharacterDatabase.GetSceneContainerPath(entry)), StringComparer.OrdinalIgnoreCase)
            .ToList();

    static bool IsSceneModelPrefab(CharacterDatabase.BundleEntry entry)
    {
        var file = Path.GetFileName(CharacterDatabase.GetSceneContainerPath(entry));
        return entry.BundleName != ScenePositionPreset && file?.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase) == true &&
            (file.StartsWith("stage_", StringComparison.OrdinalIgnoreCase) ||
             file.StartsWith("bgmodel_", StringComparison.OrdinalIgnoreCase));
    }

    static string GetScenePartName(CharacterDatabase.BundleEntry entry) =>
        !string.IsNullOrEmpty(entry?.BundleName) && ScenePartNames.TryGetValue(entry.BundleName, out var part) &&
        string.Equals(Path.GetFileName(CharacterDatabase.GetSceneContainerPath(entry)), part.File, StringComparison.OrdinalIgnoreCase)
            ? part.Label : null;

    static string GetSceneModelLabel(CharacterDatabase.BundleEntry entry)
    {
        var file = Path.GetFileName(CharacterDatabase.GetSceneContainerPath(entry));
        var part = GetScenePartName(entry);
        var stage = PrismAssembledStage.Find(entry);
        if (part != null) return $"{part} · {file}";
        if (stage is { IsUnity: true }) return $"{stage.Stage} · {file}";
        return $"{GetSceneDisplayNameCompact(entry, 54)} · {GetShortHash(entry.BundleName)}";
    }

#if UNITY_EDITOR
    public static void ValidateSceneParts(IReadOnlyList<CharacterDatabase.BundleEntry> scenes)
    {
        var models = BuildSceneModelCatalog(scenes);
        var stageModels = PrismAssembledStage.Catalog.Where(stage => stage.IsUnity && stage.Available).ToArray();
        if (models.Select(e => e.BundleName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != models.Count ||
            models.Any(e => e.BundleName == ScenePositionPreset) ||
            models.Any(e => !IsSceneModelPrefab(e) && PrismAssembledStage.Find(e) is not { Available: true, IsUnity: true }) ||
            models.Count(e => CharacterDatabase.GetSceneContainerPath(e).EndsWith(".unity", StringComparison.OrdinalIgnoreCase)) != stageModels.Length ||
            stageModels.Any(stage => !models.Any(e => e.BundleName == stage.Bundle)))
            throw new InvalidOperationException("Scene model catalog includes a non-model or dropped verified stage geometry");
        foreach (var (bundle, part) in ScenePartNames)
        {
            var model = models.Single(e => e.BundleName == bundle);
            if (GetScenePartName(model) != part.Label || !SceneMatchesSearch(model, part.Label) || !SceneMatchesSearch(model, part.File))
                throw new InvalidOperationException("Part search does not match both names: " + part.File);
        }
        foreach (var id in new[] { "SOY4TEX53VCADLPVFKR7MNATRI", "M7SO6KA2G7ZRUGVQTSJY4GNEKQ", "R5L5OVGJX4KRYISD3YWJGOZY7A" })
            if (!models.Any(e => e.BundleName == id))
                throw new InvalidOperationException("Model was dropped: " + id);
        Debug.Log($"[SceneParts] PASS namedParts={ScenePartNames.Count} staticModels={models.Count} stageModels={stageModels.Length}");
    }
#endif
}
