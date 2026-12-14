using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering.Universal;

public sealed partial class ViewerUI
{
    bool _sdMode;
    bool _sdQuitting, _sdExporting;
    bool? _sdModeChange;
    PrismSdPreview _sd;
    PrismSdPreview.Part[] _sdHeads;
    Coroutine _sdRoutine;
    IEnumerator _sdPending;
    GameObject _sdHiddenNormal;
    bool _sdNormalWasActive;
    string _sdId, _sdStatus, _sdSearch = "";
    int _sdTab;
    Vector2 _sdScroll;
    PrismSdPreview.Part _sdBody, _sdHead, _sdHair;
    readonly List<PrismSdPreview.Part> _sdAccessories = new();
    Task<PrismAnimationClipCatalog.Snapshot> _sdMotionTask;
    PrismAnimationClipCatalog.Clip[] _sdMotions;
    const int SdDressTab = 2, SdHairTab = 1, SdAccessoryTab = 3, SdMotionTab = 4;
    static readonly int[] SdTabOrder = { SdDressTab, SdHairTab, SdAccessoryTab, SdMotionTab };

    void UpdateSdPreview()
    {
        if (_sdModeChange.HasValue)
        {
            SetSdMode(_sdModeChange.Value);
            _sdModeChange = null;
        }
        if (!_sdMode) return;
        if (_sdPending != null)
        {
            var next = _sdPending;
            _sdPending = null;
            _sdRoutine = StartCoroutine(RunSd(next));
        }
        _sd?.Tick(Mathf.Min(Time.unscaledDeltaTime, .1f));
        if (_sdMotions == null && _sdMotionTask?.Status == TaskStatus.RanToCompletion)
            _sdMotions = _sdMotionTask.Result.Clips.Where(c => c.IsSDMotion && c.IsHumanoid && !string.IsNullOrEmpty(c.Address))
                .OrderBy(c => c.Address, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    void SetSdMode(bool enabled)
    {
        if (_sdMode == enabled) return;
        if (enabled)
        {
            try
            {
                if (_sd == null)
                {
                    var preview = new PrismSdPreview();
                    _sdHeads = preview.Parts.Where(part => part.role == "head")
                        .OrderBy(part => part.id, StringComparer.Ordinal).ToArray();
                    _sd = preview;
                }
            }
            catch (Exception e)
            {
                ShowExportToast("无法读取 SD 资源索引：" + e.Message, false);
                return;
            }
            AnimationPlayer.Instance?.Stop();
            _playingAnim = "";
            if (IsSceneTab(_rightTab)) CharacterLoader.Instance?.ClearScene();
            _sdHiddenNormal = CharacterLoader.Instance?.CurrentModel;
            _sdNormalWasActive = _sdHiddenNormal != null && _sdHiddenNormal.activeSelf;
            if (_sdHiddenNormal != null) _sdHiddenNormal.SetActive(false);
            _sdMode = true;
            _sdTab = SdDressTab;
            _sdStatus = "选择角色开始 SD 预览。";
            _sdId = null;
            _sdScroll = Vector2.zero;
            _sdSearch = "";
            var head = _sdHeads.FirstOrDefault(part => part.available && part.id == _selectedChar?.PadLeft(2, '0'));
            if (head != null) SelectSdCharacter(head);
        }
        else
        {
            if (_sdRoutine != null) StopCoroutine(_sdRoutine);
            _sdRoutine = null;
            _sdPending = null;
            _sd.Clear();
            _sdMode = false;
            _sdAccessories.Clear();
            if (_sdHiddenNormal != null && !_sdQuitting)
            {
                _sdHiddenNormal.SetActive(_sdNormalWasActive);
                var loader = CharacterLoader.Instance;
                var face = loader?.CurrentHead?.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r.name == "face");
                if (face != null) Camera.main?.GetComponent<OrbitCamera>()?.SetCharacterFacing(face.transform.forward);
                loader?.FrameModelForViewer("return from SD");
            }
            _sdHiddenNormal = null;
        }
        _wardrobePanelOpen = true;
        _settingsOpen = false;
        RefreshSceneLighting();
        RecoveredPrismRendererFeature.InvalidateDrawList();
    }

    IEnumerator RunSd(IEnumerator next)
    {
        yield return null; // Always establish the owning coroutine before completion.
        try
        {
            yield return next;
            _sdStatus = _sd.Error ?? (_sd.Clip != null ? "正在播放：" + _sd.Clip.name : "SD 模型已加载。");
        }
        finally { _sdRoutine = null; }
    }

    void SelectSdCharacter(PrismSdPreview.Part head)
    {
        _sdId = head.id;
        _sdAccessories.Clear();
        _sdHead = head;
        _sdBody = _sd.Options("dress", _sdId).Where(p => p.available).OrderByDescending(p => p.id == _sdId).FirstOrDefault();
        _sdHair = _sd.Options("hair", _sdId).FirstOrDefault(p => p.available);
        RequestSdLoad();
    }

    void RequestSdLoad()
    {
        _sdStatus = "正在读取本机 SD 资源…";
        _sdPending = _sd.Load(_sdBody, _sdHead, _sdHair, _sdAccessories.ToArray());
    }

    void SetSdTab(int tab)
    {
        if (_sdTab == tab) return;
        _sdTab = tab;
        _sdScroll = Vector2.zero;
        _sdSearch = "";
        if (tab == SdMotionTab && _sdMotionTask == null)
            _sdMotionTask = PrismAnimationClipCatalog.BeginLoad(PrismDataPaths.File("prism_animation_clip_catalog.tsv"));
    }

    void DrawSdPanel(Rect rect)
    {
        GUILayout.BeginArea(rect);
        if (!string.IsNullOrEmpty(_sdStatus)) GUILayout.Label(_sdStatus, SceneStatusStyle);
        GUILayout.Space(6);
        var query = WorkspaceSearch("搜索名称或编号", "WorkspaceSdSearch", _sdSearch);
        if (query != _sdSearch) _sdScroll = Vector2.zero;
        _sdSearch = query;
        if (_sdId != null)
            GUILayout.Label("已选角色：" + _sdId + " " + SdCharacterName(_sdId), _smallStyle);
        var prior = GUI.enabled;
        GUI.enabled = prior && _sdRoutine == null && _sdPending == null && !_exportBusy && !FbxExporter.IsExportBusy;
        _sdScroll = GUILayout.BeginScrollView(_sdScroll);
        if (_sdTab == SdMotionTab)
        {
            if (_sd.Clip != null && GUILayout.Button("停止 SD 动作", _btnStyle, GUILayout.Height(29)))
            {
                _sd.Stop();
                _sdStatus = "已停止 SD 动作。";
            }
            if (_sdMotions == null) GUILayout.Label(_sdMotionTask?.IsFaulted == true ? "SD 动作索引读取失败。" : "正在准备 SD 动作索引…", _smallStyle);
            else if (PrismSdPreview.RenderRoot == null) GUILayout.Label("请先加载 SD 角色。", _smallStyle);
            else
            {
                foreach (var motion in _sdMotions.Where(m => SdMatches(m.Address)))
                    if (DrawSdListRow($"{Path.GetFileNameWithoutExtension(motion.Address)}   {motion.Length:F1}s", false))
                    {
                        _sdStatus = "正在读取 SD 动作…";
                        _sdPending = _sd.Play(motion);
                    }
            }
        }
        else if (_sdId == null) GUILayout.Label("请先选择角色。", _smallStyle);
        else
        {
            var role = _sdTab == SdDressTab ? "dress" : _sdTab == SdHairTab ? "hair" : "acce";
            foreach (var p in _sd.Options(role, _sdId).Where(p => SdMatches(p.address)))
            {
                var selected = p == _sdBody || p == _sdHair || _sdAccessories.Contains(p);
                var enabled = GUI.enabled;
                GUI.enabled &= p.available;
                if (DrawSdListRow(Path.GetFileNameWithoutExtension(p.address) + (p.available ? "" : " · 本机资源不完整"), selected))
                {
                    if (role == "dress") _sdBody = p;
                    else if (role == "hair") _sdHair = p;
                    else if (!_sdAccessories.Remove(p)) _sdAccessories.Add(p);
                    RequestSdLoad();
                }
                GUI.enabled = enabled;
            }
        }
        GUILayout.EndScrollView();
        GUI.enabled &= PrismSdPreview.RenderRoot != null;
        var exportMotion = SdExportMotion;
        var exportLabel = _sdExporting ? $"正在导出 SD · {FbxExporter.Progress01:P0}"
            : exportMotion != null ? "导出 SD 模型和动作" : "导出 SD 模型（静态）";
        if (GUILayout.Button(exportLabel, _workspaceExportButton, GUILayout.Height(39)))
        {
            _sdPending = ExportSdModel(exportMotion);
        }
        GUI.enabled = prior;
        GUILayout.EndArea();
    }

    bool DrawSdListRow(string label, bool selected)
    {
        var rect = GUILayoutUtility.GetRect(0f, 30f, GUILayout.ExpandWidth(true));
        var clicked = GUI.Button(rect, label, selected ? _workspaceSelectedRow : _workspaceListRow);
        DrawUiRect(new Rect(rect.x, rect.yMax - 1f, rect.width, 1f), WorkspaceLine);
        return clicked;
    }

    bool SdMatches(string text) => string.IsNullOrWhiteSpace(_sdSearch) ||
        text.IndexOf(_sdSearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;

    static string SdCharacterName(string id) => CharacterDatabase.CharIdToName(id.TrimStart('0'));

    void OnApplicationQuit() => _sdQuitting = true;

    AnimationClip SdExportMotion => FbxExporter.IncludeAnimation ? _sd?.Clip : null;

    IEnumerator ExportSdModel(AnimationClip motion)
    {
        var root = PrismSdPreview.RenderRoot;
        var folder = FbxExporter.OutputFolder;
        var stem = motion != null ? root.name + "_" + FbxExporter.SanitizeFileName(motion.name) : root.name;
        var path = Path.Combine(folder, stem + ".fbx");
        _sdExporting = true;
        try
        {
            if (motion == null) _sd.Stop();
            _sdStatus = "正在导出 SD 贴图…";
            FbxExporter.ReportProgress("导出 SD 贴图", 0f);
            yield return null;
            yield return FbxExporter.ExportAllRawTexturesRoutine(root, root.name, folder);
            _sdStatus = motion != null ? "正在烘焙 SD 动作…" : "正在导出静态 SD FBX…";
            var ok = false;
            var summary = "此版本未包含 FBX SDK";
#if UNITY_EDITOR || FBXSDK_RUNTIME
            yield return RuntimeFbxSdkExporter.ExportRoutine(root, path,
                Path.Combine(folder, root.name + "_Textures"),
                (success, message) => { ok = success; summary = message; },
                singleSkeleton: true, blenderMaterials: null, exportNeutralPose: motion == null, sdMotion: motion);
#endif
            if (ok) FbxExporter.ReportProgress("完成", 1f);
            ShowExportToast(ok ? "SD FBX 已导出：" + path : "SD FBX 导出失败：" + summary, ok);
        }
        finally { _sdExporting = false; }
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void StartSdProbe()
    {
        var args = Environment.GetCommandLineArgs();
        var picker = args.Contains("-prismSdPickerProbe");
        var surface = args.Contains("-prismSdSurfaceProbe");
        if (!surface && !picker && !args.Contains("-prismSdPreviewProbe")) return;
        Application.runInBackground = true;
        var ui = FindFirstObjectByType<ViewerUI>();
        ui.StartCoroutine(surface ? ui.RunSdSurfaceProbe() : picker ? ui.RunSdPickerProbe() : ui.RunSdProbe());
    }

    IEnumerator RunSdSurfaceProbe()
    {
        var args = Environment.GetCommandLineArgs();
        var path = Path.GetFullPath(args[Array.IndexOf(args, "-prismSdOutput") + 1]);
        Directory.CreateDirectory(path);
        Screen.SetResolution(1280, 800, FullScreenMode.Windowed);
        var deadline = Time.realtimeSinceStartupAsDouble + 60;
        while (!_dbReady && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        var camera = Camera.main;
        var cameraData = camera.GetUniversalAdditionalCameraData();
        var ordinaryAntialiasing = cameraData.antialiasing;
        SetSdMode(true);
        while (_sdPending != null || _sdRoutine != null) yield return null;
        _wardrobePanelOpen = _wardrobeCharacterDrawer = false;
        var head = _sdHeads.Single(part => part.id == "02");
        SelectSdCharacter(head);
        _sdBody = _sd.Options("dress", head.id).Single(part => part.address == "sd_dress_0200_sgfprm_00.prefab");
        RequestSdLoad();
        while ((_sdPending != null || _sdRoutine != null) && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        if (!_dbReady || PrismSdPreview.RenderRoot?.name != "SD_02_sd_dress_0200_sgfprm_00" || _sd.Error != null)
        {
            Debug.LogError("[SDSurface] failed to equip " + _sd.Error);
            Application.Quit(1);
            yield break;
        }

        camera.GetComponent<OrbitCamera>().enabled = false;
        var face = PrismSdPreview.RenderHead.GetComponentsInChildren<Renderer>(true).First(r => r.name == "face");
        var front = Vector3.ProjectOnPlane(face.transform.forward, Vector3.up).normalized;
        var target = face.bounds.center - Vector3.up * (face.bounds.size.y * .28f);
        var distance = face.bounds.size.magnitude * 2.4f;
        camera.transform.position = target + front * distance + Vector3.up * (distance * .08f);
        camera.transform.LookAt(target);
        camera.orthographic = false;
        camera.fieldOfView = 35f;
        camera.ResetProjectionMatrix();
        SetGameWardrobeLighting(true);

        var bodySkin = PrismSdPreview.RenderRoot.GetComponentsInChildren<SkinnedMeshRenderer>(true)
            .SelectMany(renderer => renderer.sharedMaterials)
            .Where(material => material != null && PrismCharacterSkinColors.IsDressSkinPrimary(material.name))
            .Distinct().ToArray();
        Color Encode(Color value) => QualitySettings.activeColorSpace == ColorSpace.Linear ? value.gamma : value;
        bool MatchesPalette(Material material, Color bright, Color dark) =>
            (material.GetVector("_BrightColor") - (Vector4)Encode(bright)).sqrMagnitude < 1e-6f &&
            (material.GetVector("_DarkColor") - (Vector4)Encode(dark)).sqrMagnitude < 1e-6f;
        if (!PrismCharacterSkinColors.TryGet(2, out var palette) ||
            !MatchesPalette(face.sharedMaterial, palette.FaceBright, palette.FaceDark) || bodySkin.Length == 0 ||
            !bodySkin.All(material => MatchesPalette(material, palette.BodyBright, palette.BodyDark)))
        {
            Debug.LogError("[SDSurface] Face or body is missing its character skin palette");
            Application.Quit(1);
            yield break;
        }

        RecoveredPrismRendererFeature.ForceDrawOutline = true;
        RecoveredPrismRendererFeature.InvalidateDrawList();
        yield return CaptureWardrobeFrame(Path.Combine(path, "01_normal.png"));
        RecoveredPrismRendererFeature.ForceDrawOutline = false;
        RecoveredPrismRendererFeature.InvalidateDrawList();
        yield return CaptureWardrobeFrame(Path.Combine(path, "02_no_outline.png"));
        if (cameraData.antialiasing != AntialiasingMode.SubpixelMorphologicalAntiAliasing)
        {
            Debug.LogError("[SDSurface] SD preview is not using camera SMAA");
            Application.Quit(1);
            yield break;
        }
        var antialiasing = cameraData.antialiasing;
        cameraData.antialiasing = AntialiasingMode.None;
        yield return CaptureWardrobeFrame(Path.Combine(path, "03_no_outline_or_smaa.png"));
        cameraData.antialiasing = antialiasing;

        var direction = Quaternion.AngleAxis(70f, Vector3.up) * front;
        camera.transform.position = target + direction * distance + Vector3.up * (distance * .08f);
        camera.transform.LookAt(target);
        RecoveredPrismRendererFeature.ForceDrawOutline = true;
        RecoveredPrismRendererFeature.InvalidateDrawList();
        yield return CaptureWardrobeFrame(Path.Combine(path, "04_side.png"));
        SetSdMode(false);
        if (cameraData.antialiasing != ordinaryAntialiasing)
        {
            Debug.LogError("[SDSurface] Switching back did not restore the ordinary camera");
            Application.Quit(1);
            yield break;
        }
        Debug.Log("[SDSurface] COMPLETE " + path);
        Application.Quit(0);
    }

    IEnumerator RunSdPickerProbe()
    {
        using var probe = new PrismCoroutineBatch(new[] { VerifySdCharacterPicker() }, concurrency: 1);
        yield return probe.Run();
        if (probe.Error != null)
            Debug.LogError("[SDPicker] FAIL " + probe.Error);
        else
            Debug.Log("[SDPicker] PASS shared search, mode switch, sidebar collapse and restore in both modes, SD tabs and ordinary preview restoration");
        Application.Quit(probe.Error == null ? 0 : 1);
    }

    IEnumerator VerifySdCharacterPicker()
    {
        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        var deadline = Time.realtimeSinceStartupAsDouble + 45d;
        while (!_dbReady && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        Check(_dbReady && !_sdMode, "Ordinary character picker did not initialize");
        _wardrobePanelOpen = _wardrobeCharacterDrawer = false;
        ToggleWardrobeSettings();
        Check(WardrobeSettingsVisible && !WardrobeCharacterDrawerVisible && !WardrobeCategoryVisible && !WardrobeActionsVisible,
            "The settings page did not replace the ordinary wardrobe and its actions");
        ToggleWardrobePanel();
        Check(!WardrobeUtilityPageVisible && !WardrobeCategoryVisible, "Settings stayed visible when the ordinary panel collapsed");
        ToggleWardrobePanel();
        Check(WardrobeSettingsVisible, "The ordinary panel did not restore its settings");
        ToggleWardrobeCharacterDrawer();
        Check(WardrobeCharacterDrawerVisible && !WardrobeSettingsVisible && !WardrobeCategoryVisible && !WardrobeActionsVisible,
            "The ordinary character picker did not replace the other page and actions");
        _characterSearch = "02";
        ToggleWardrobePanel();
        Check(!WardrobeUtilityPageVisible, "The ordinary character picker stayed visible after collapse");
        ToggleWardrobePanel();
        Check(WardrobeCharacterDrawerVisible, "The ordinary panel did not restore its character picker");
        Check(WardrobeCharacterRows().Where(row => MatchesCharacterSearch(row.Id)).Single().Id == "2",
            "Searching the displayed character number did not match");
        SelectWardrobeCharacter("18", null);
        while (IsCharacterLoadPending && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        var normal = CharacterLoader.Instance.CurrentModel;
        Check(_selectedChar == "18" && normal != null && normal.activeSelf && !_wardrobeCharacterDrawer,
            "The ordinary row did not open its model and close the picker");

        deadline = Time.realtimeSinceStartupAsDouble + 45d;
        _wardrobeCharacterDrawer = true;
        _characterSearch = "  tORu  ";
        RequestWardrobeCharacterMode(true);
        while (!CanChangeWardrobeCharacter && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        Check(_sdMode && _wardrobeCharacterDrawer && !normal.activeSelf && _sdId == "18" &&
            PrismSdPreview.RenderRoot != null && _sd.Error == null, _sdStatus ?? "The SD mode did not open in the same picker");
        ToggleWardrobeSettings();
        Check(WardrobeSettingsVisible && !WardrobeCharacterDrawerVisible && !WardrobeCategoryVisible && _sdMode,
            "The settings page did not replace the SD wardrobe");
        ToggleWardrobePanel();
        Check(!WardrobeUtilityPageVisible, "Settings stayed visible when the SD panel collapsed");
        ToggleWardrobeSettings();
        Check(WardrobeSettingsVisible, "The SD settings entry did not reopen a collapsed panel");
        ToggleWardrobeSettings();
        Check(!WardrobeUtilityPageVisible && WardrobeCategoryVisible, "Closing settings did not restore the SD wardrobe");
        ToggleWardrobeCharacterDrawer();
        ToggleWardrobePanel();
        Check(!WardrobeUtilityPageVisible, "The SD character picker stayed visible after collapse");
        ToggleWardrobeCharacterDrawer();
        Check(WardrobeCharacterDrawerVisible && !WardrobeSettingsVisible && !WardrobeCategoryVisible && _sdMode && _sdId == "18",
            "The SD character entry did not reopen a collapsed panel");
        var results = WardrobeCharacterRows().Where(row => MatchesCharacterSearch(row.Id)).ToArray();
        Check(results.Length == 1 && results[0].Id == "20" && results[0].Head.available,
            "The SD picker did not preserve the search for Toru");
        var unavailable = WardrobeCharacterRows().FirstOrDefault(row => !row.Head.available);
        if (unavailable.Head != null)
        {
            SelectWardrobeCharacter(unavailable.Id, unavailable.Head);
            Check(_wardrobeCharacterDrawer && _sdId == "18", "A missing SD model changed the selection");
        }
        SelectWardrobeCharacter(results[0].Id, results[0].Head);
        while (!CanChangeWardrobeCharacter && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        Check(!_wardrobeCharacterDrawer && _selectedChar == "18" && _sdId == "20" && _sd.Error == null &&
            PrismSdPreview.RenderRoot?.name.StartsWith("SD_20_", StringComparison.Ordinal) == true,
            _sdStatus ?? "The SD row did not load its own character");

        var ordinaryTab = _rightTab;
        Check(_sdTab == SdDressTab, "The SD sidebar did not default to clothing");
        foreach (var tab in SdTabOrder.Skip(1))
        {
            _wardrobePanelOpen = false;
            _wardrobeCharacterDrawer = true;
            _sdSearch = "previous tab";
            _sdScroll = Vector2.one;
            OpenWardrobeNavigationTab(tab);
            Check(_sdTab == tab && _rightTab == ordinaryTab && _wardrobePanelOpen && !_wardrobeCharacterDrawer &&
                _sdSearch == "" && _sdScroll == Vector2.zero && _sdId == "20", "The SD sidebar did not switch its own panel");
        }
        while (_sdMotions == null && !_sdMotionTask.IsFaulted && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        Check(_sdMotions?.Length > 0, "The SD sidebar did not load its animation catalog");

        OpenWardrobeNavigationTab(SdDressTab);
        var roster = WardrobeCharacterRows().Where(row => row.Head.available).ToArray();
        foreach (var (id, head) in roster)
        {
            SelectWardrobeCharacter(id, head);
            deadline = Time.realtimeSinceStartupAsDouble + 25d;
            while (!CanChangeWardrobeCharacter && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            Check(CanChangeWardrobeCharacter && _sd.Error == null &&
                PrismSdPreview.RenderRoot?.name.StartsWith("SD_" + head.id + "_", StringComparison.Ordinal) == true,
                $"Q version of character {head.id} failed to load: {_sdStatus}");

            var verifiedDress = head.id switch
            {
                "01" => "sd_dress_0028_01spci_00.prefab",
                "26" => "sd_dress_0188_26pl01_00.prefab",
                _ => null
            };
            if (verifiedDress == null) continue;
            _sdBody = _sd.Options("dress", head.id).Single(part => part.address == verifiedDress && part.available);
            RequestSdLoad();
            deadline = Time.realtimeSinceStartupAsDouble + 25d;
            while (!CanChangeWardrobeCharacter && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
            Check(CanChangeWardrobeCharacter && _sd.Error == null &&
                PrismSdPreview.RenderRoot?.name == "SD_" + head.id + "_" + Path.GetFileNameWithoutExtension(verifiedDress),
                $"Q dress {verifiedDress} failed to load: {_sdStatus}");
        }
        Debug.Log($"[SDPicker] Roster verified {roster.Length}/{_sdHeads.Length} and both newly available outfits");
        _wardrobeCharacterDrawer = true;
        RequestWardrobeCharacterMode(false);
        yield return null;
        yield return null;
        Check(!_sdMode && _rightTab == ordinaryTab && _wardrobeCharacterDrawer && _selectedChar == "18" && normal.activeSelf &&
            PrismSdPreview.RenderRoot == null && WardrobeCharacterRows().Where(row => MatchesCharacterSearch(row.Id)).Single().Id == "20",
            "Switching back did not restore the ordinary model and shared picker");
    }

    IEnumerator RunSdProbe()
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!_dbReady)
        {
            if (timer.Elapsed.TotalSeconds > 20) { Application.Quit(1); yield break; }
            yield return null;
        }
        var args = Environment.GetCommandLineArgs();
        var outputArg = Array.IndexOf(args, "-prismSdOutput");
        var path = outputArg >= 0 && outputArg + 1 < args.Length ? Path.GetFullPath(args[outputArg + 1]) :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "PrismViewer_logs",
                "sd_preview_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(path);
        Debug.Log("[SDProbe] output=" + path);
        yield return EquipCostumeSetForRenderProbe("18", "m_dress_2219_18imcf_00.prefab", "318010");
        var normal = CharacterLoader.Instance.CurrentModel;
        SetSdMode(true);
        while (_sdPending != null || _sdRoutine != null) yield return null;
        if (!_sdMode || normal.activeSelf || PrismSdPreview.RenderRoot == null || _sd.Error != null)
        {
            Debug.LogError("[SDProbe] initial switch failed: " + _sdStatus);
            Application.Quit(1);
            yield break;
        }
        _sdAccessories.Add(_sd.Options("acce", "18").Single(p => p.address == "sd_acce_00001_btbsky_01_18.prefab"));
        RequestSdLoad();
        while (_sdPending != null || _sdRoutine != null) yield return null;
        if (_sd.Error != null) { Debug.LogError("[SDProbe] " + _sd.Error); Application.Quit(1); yield break; }
        SetSdTab(SdMotionTab);
        while (_sdMotions == null && !_sdMotionTask.IsFaulted) yield return null;
        var clip = _sdMotions.Single(c => c.Address == "motsd_oshigoto_model_main_d.anim");
        yield return _sd.Play(clip);
        var head = _sd.Animator.GetBoneTransform(HumanBodyBones.Head);
        var upper = _sd.Animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        var face = PrismSdPreview.RenderHead.transform;
        if (_sd.Clip == null || head == null || upper == null || face.parent != head)
        {
            Debug.LogError("[SDProbe] animation or original head attachment invalid: " + _sd.Error);
            Application.Quit(1);
            yield break;
        }
        var bodyBones = new[] { head, upper, _sd.Animator.GetBoneTransform(HumanBodyBones.RightUpperArm),
            _sd.Animator.GetBoneTransform(HumanBodyBones.Spine), _sd.Animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg) };
        var initialAngles = bodyBones.Select(t => t.localRotation).ToArray();
        var faceRel = face.localPosition;
        var maxMotion = 0f;
        var deadline = Time.realtimeSinceStartup + 1.2f;
        while (Time.realtimeSinceStartup < deadline)
        {
            yield return null;
            for (var i = 0; i < bodyBones.Length; i++)
                maxMotion = Mathf.Max(maxMotion, Quaternion.Angle(initialAngles[i], bodyBones[i].localRotation));
        }
        if (maxMotion < 1f || (face.localPosition - faceRel).sqrMagnitude > 1e-8f)
        {
            Debug.LogError($"[SDProbe] missing motion or detached head angle={maxMotion}");
            Application.Quit(1);
            yield break;
        }
        yield return CaptureWardrobeFrame(Path.Combine(path, "18-motion.png"));
        var oldOutput = FbxExporter.CustomOutputFolder;
        var oldDefault = FbxExporter.UseDefaultOutputPath;
        var oldInclude = FbxExporter.IncludeAnimation;
        var modelName = PrismSdPreview.RenderRoot.name;
        var playingClip = _sd.Clip;
        var animatedPath = Path.Combine(path, modelName + "_" + FbxExporter.SanitizeFileName(playingClip.name) + ".fbx");
        var staticPath = Path.Combine(path, modelName + ".fbx");
        try
        {
            FbxExporter.UseDefaultOutputPath = false;
            FbxExporter.CustomOutputFolder = path;
            FbxExporter.IncludeAnimation = true;
            yield return ExportSdModel(SdExportMotion);
            if (!File.Exists(animatedPath) || _sd.Clip != playingClip || face.parent != head)
            {
                Debug.LogError("[SDProbe] animated FBX missing or export interrupted the preview rig");
                Application.Quit(1);
                yield break;
            }
            FbxExporter.IncludeAnimation = false;
            yield return ExportSdModel(SdExportMotion);
            FbxExporter.IncludeAnimation = true;
            if (!File.Exists(staticPath) || SdExportMotion != null)
            {
                Debug.LogError("[SDProbe] static FBX missing or stopped clip still selected for export");
                Application.Quit(1);
                yield break;
            }
        }
        finally
        {
            FbxExporter.IncludeAnimation = oldInclude;
            FbxExporter.CustomOutputFolder = oldOutput;
            FbxExporter.UseDefaultOutputPath = oldDefault;
        }
        yield return CaptureWardrobeFrame(Path.Combine(path, "18-rest.png"));
        yield return CaptureSdShaderLayers(path, "18");
        var exportedTextures = Directory.EnumerateFiles(path, "*.png", SearchOption.AllDirectories)
            .Count(file => Path.GetDirectoryName(file) != path);
        if (exportedTextures == 0)
        {
            Debug.LogError("[SDProbe] export did not write any texture sidecars");
            Application.Quit(1);
            yield break;
        }
        SelectSdCharacter(_sdHeads.Single(head => head.id == "20"));
        while (_sdPending != null || _sdRoutine != null) yield return null;
        if (_sd.Error != null || PrismSdPreview.RenderRoot == null || !PrismSdPreview.RenderRoot.name.StartsWith("SD_20_", StringComparison.Ordinal))
        {
            Debug.LogError("[SDProbe] 20 load failed: " + _sd.Error);
            Application.Quit(1);
            yield break;
        }
        SetSdTab(SdDressTab);
        yield return CaptureWardrobeFrame(Path.Combine(path, "20-rest.png"));
        yield return CaptureSdShaderLayers(path, "20");
        SetSdMode(false);
        yield return CaptureWardrobeFrame(Path.Combine(path, "normal-restored.png"));
        if (PrismSdPreview.RenderRoot != null || !normal.activeSelf)
        {
            Debug.LogError("[SDProbe] ordinary preview did not restore");
            Application.Quit(1);
            yield break;
        }
        Debug.Log($"[SDProbe] PASS characters=18,20 motions={_sdMotions.Length} measuredBoneChange={maxMotion:F2} animatedFbx=True staticFbx=True textures={exportedTextures} regularRestored=True");
        Application.Quit(0);
    }

    static IEnumerator CaptureSdShaderLayers(string path, string character)
    {
        foreach (var layer in new[] { ("eyes", "Anim2D3D/EyeBall"), ("cards", "Prism/SD/Character Unlit") })
        {
            var visible = PrismSdPreview.RenderHead.GetComponentsInChildren<Renderer>()
                .Where(renderer => renderer.enabled && renderer.sharedMaterials.Any(material =>
                    material != null && material.shader.name == layer.Item2)).ToArray();
            try
            {
                foreach (var renderer in visible) renderer.enabled = false;
                yield return CaptureWardrobeFrame(Path.Combine(path, character + "-without-" + layer.Item1 + ".png"));
            }
            finally
            {
                foreach (var renderer in visible) renderer.enabled = true;
            }
        }
    }
}
