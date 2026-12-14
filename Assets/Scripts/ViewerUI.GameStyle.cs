using System.Collections.Generic;
using System.Linq;
using UnityEngine;

// Presentation only: verified thumbnail mappings, async loads and exports stay
// in ViewerUI.cs. No runtime assets, materials or animation data are changed.
public sealed partial class ViewerUI
{
    public static float PreviewCenterXNormalized { get; private set; } = .5f;
    public static bool WardrobePreviewActive { get; private set; }
    internal static Rect? MvPreviewArea { get; private set; }
    bool _wardrobeCharacterDrawer = true;
    bool _wardrobeEquippedOnly, _wardrobeDescending;
    string _wardrobeFacingCharacter;
    bool _wardrobePanelOpen = true;
    Vector2 _wardrobeSettingsScroll;
    GUISkin _wardrobeSkin;
    GUIStyle _workspaceDarkSurface, _wardrobeWhiteLabel, _workspacePlaybackLabel, _workspaceSection, _workspaceSearchPrompt, _workspaceClippedLabel, _workspaceDisclosureOpen;
    GUIStyle _workspaceListRow, _workspaceSelectedRow, _workspaceRowAction, _wardrobeSelectedCard, _wardrobeSlot;
    GUIStyle _wardrobeBadge, _workspaceExportButton, _wardrobeCardTitle, _wardrobeRail, _wardrobeRailSelected;
    GUIStyle _itemPlaceholderLabel;
    Rect _sosPlaybackRect, _wardrobeToolsRect;
    readonly List<Texture2D> _wardrobeTextures = new();
    readonly Dictionary<bool, Texture2D> _itemPlaceholderGlyphs = new();
    static readonly Color WorkspaceInk = new Color32(38, 41, 44, 255);
    internal static readonly Color MvPreviewMatte = new Color32(32, 34, 36, 255);
    static readonly Color WorkspaceSurface = new Color32(235, 236, 237, 255);
    static readonly Color WorkspaceMuted = new Color32(81, 86, 92, 255);
    static readonly Color WorkspaceLine = new Color32(185, 189, 193, 255);
    static readonly Color WorkspaceAccent = new Color32(47, 89, 135, 255);
    static readonly Color WorkspaceSelection = new Color32(214, 227, 242, 255);
    static readonly Color WardrobeCyan = new Color32(130, 186, 247, 255);
    static readonly Color WorkspaceRailLine = new Color32(79, 83, 89, 255);
    static readonly int[] WardrobeTabOrder = { 2, 1, 0, 3, 4, SceneMvTab, ScenePartsTab, 6 };
    const float WardrobeOutfitRowHeight = 164f;
    bool WardrobeCharacterDrawerVisible => _wardrobePanelOpen && _wardrobeCharacterDrawer && !_settingsOpen;
    bool WardrobeSettingsVisible => _wardrobePanelOpen && _settingsOpen;
    bool WardrobeUtilityPageVisible => WardrobeCharacterDrawerVisible || WardrobeSettingsVisible;
    bool WardrobeCategoryVisible => _wardrobePanelOpen && !WardrobeUtilityPageVisible;
    bool WardrobeActionsVisible => WardrobeCategoryVisible && !_sdMode && !IsSceneMvTab;

    void InitWardrobeStyles()
    {
        if (_wardrobeSkin != null) return;
        var slot = WardrobeTexture(new Color32(223, 225, 228, 255), WorkspaceLine, 1);
        var thumb = WardrobeTexture(new Color32(138, 144, 151, 255), new Color32(138, 144, 151, 255), 1);
        var dark = WardrobeTexture(new Color32(42, 44, 48, 255), WorkspaceRailLine, 0);
        var railHover = WardrobeTexture(new Color32(61, 64, 69, 255), new Color32(86, 91, 97, 255), 1);
        var railSelected = WardrobeTexture(new Color32(59, 75, 94, 255), new Color32(91, 110, 133, 255), 1);
        _workspaceDarkSurface = WardrobeBox(dark);
        _wardrobeSelectedCard = WardrobeBox(_boxStyle.normal.background);
        _wardrobeSlot = WardrobeBox(slot);
        _workspaceListRow = new GUIStyle(_btnStyle)
        {
            normal = { background = null },
            hover = { background = slot }, focused = { background = slot },
            padding = new RectOffset(9, 9, 0, 0)
        };
        _workspaceSelectedRow = new GUIStyle(_workspaceListRow)
        {
            normal = { background = _boxStyle.normal.background },
            hover = { background = _boxStyle.normal.background }, focused = { background = _boxStyle.normal.background }
        };
        _wardrobeWhiteLabel = new GUIStyle(_lblStyle) { fontSize = 13, normal = { textColor = new Color32(230, 232, 235, 255) }, wordWrap = true };
        _workspacePlaybackLabel = new GUIStyle(_wardrobeWhiteLabel)
        {
            wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft,
            padding = new RectOffset(0, 0, 0, 0)
        };
        _wardrobeCardTitle = new GUIStyle(_headerStyle) { fontSize = 14, clipping = TextClipping.Clip };
        _workspaceSection = new GUIStyle(_smallStyle) { fontStyle = FontStyle.Bold, fontSize = 13, normal = { textColor = WorkspaceInk } };
        _workspaceSearchPrompt = new GUIStyle(_smallStyle) { alignment = TextAnchor.MiddleLeft, padding = new RectOffset(10, 8, 0, 0), clipping = TextClipping.Clip };
        _workspaceClippedLabel = new GUIStyle(_lblStyle) { alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
        _workspaceRowAction = new GUIStyle(_smallStyle) { alignment = TextAnchor.MiddleRight, normal = { textColor = WorkspaceAccent } };
        _workspaceDisclosureOpen = new GUIStyle(_segmentStyle)
        {
            fontStyle = FontStyle.Bold,
            normal = { background = _boxStyle.normal.background, textColor = WorkspaceAccent }
        };
        _wardrobeBadge = new GUIStyle(_smallStyle) { alignment = TextAnchor.MiddleCenter, fontSize = 11, fontStyle = FontStyle.Bold,
            normal = { textColor = WorkspaceAccent } };
        _workspaceExportButton = new GUIStyle(_primaryBtnStyle) { fontSize = 14 };
        var railText = new Color32(215, 218, 222, 255);
        _wardrobeRail = new GUIStyle(_btnStyle)
        {
            alignment = TextAnchor.MiddleCenter, fontSize = 13,
            normal = { background = null, textColor = railText },
            hover = { background = railHover, textColor = Color.white },
            active = { background = railSelected, textColor = Color.white },
            focused = { background = railHover, textColor = Color.white },
            padding = new RectOffset(2, 2, 0, 0), border = new RectOffset(2, 2, 2, 2)
        };
        _wardrobeRailSelected = new GUIStyle(_wardrobeRail)
        {
            fontStyle = FontStyle.Bold,
            normal = { background = railSelected, textColor = Color.white },
            hover = { background = railSelected }, focused = { background = railSelected }
        };
        _itemPlaceholderLabel = new GUIStyle(_smallStyle) { alignment = TextAnchor.MiddleCenter, fontSize = 12 };
        _wardrobeSkin = Instantiate(GUI.skin); _wardrobeSkin.hideFlags = HideFlags.HideAndDontSave;
        _wardrobeSkin.button = new GUIStyle(_btnStyle) { alignment = TextAnchor.MiddleCenter };
        _wardrobeSkin.label = new GUIStyle(_lblStyle);
        _wardrobeSkin.verticalScrollbar.normal.background = slot;
        _wardrobeSkin.verticalScrollbarThumb.normal.background = thumb;
        _wardrobeSkin.verticalScrollbarThumb.hover.background = _primaryBtnStyle.normal.background;
        _wardrobeSkin.horizontalSliderThumb.normal.background = thumb;
    }

    static GUIStyle WardrobeBox(Texture2D texture) => new(GUIStyle.none) { normal = { background = texture }, border = new RectOffset(2, 2, 2, 2) };

    Texture2D WardrobeTexture(Color fill, Color border, float radius = 4)
    {
        const int size = 32;
        var pixels = new Color[size * size];
        for (var y = 0; y < size; y++) for (var x = 0; x < size; x++)
        {
            var q = new Vector2(Mathf.Abs(x + .5f - 16) - (16 - radius), Mathf.Abs(y + .5f - 16) - (16 - radius));
            var d = new Vector2(Mathf.Max(q.x, 0), Mathf.Max(q.y, 0)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0) - radius;
            var c = Color.Lerp(border, fill, Mathf.Clamp01(-d - .2f)); c.a *= Mathf.Clamp01(.5f - d); pixels[y * size + x] = c;
        }
        return WardrobePixels(size, size, pixels);
    }

    Texture2D WardrobePixels(int width, int height, Color[] pixels)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
        texture.SetPixels(pixels); texture.Apply(false, true); _wardrobeTextures.Add(texture); return texture;
    }

    static (Rect Rail, Rect Panel, Rect Actions, Rect Preview) WardrobeLayout(
        float width, float height, bool panelOpen, bool showActions)
    {
        var railWidth = width < 1100f ? 82f : 92f;
        var rail = new Rect(width - railWidth, 0, railWidth, height);
        var right = rail.x;
        var minimumPreview = Mathf.Min(265f, right * .4f);
        var panelWidth = Mathf.Max(1, Mathf.Min(Mathf.Clamp(width * .425f, 408f, 700f), right - minimumPreview));
        var panel = new Rect(right - panelWidth, 0, panelWidth, height);
        var actions = Rect.zero;
        if (showActions)
        {
            const float footerHeight = 55f;
            actions = new Rect(panel.x, rail.yMax - footerHeight, panel.width, footerHeight);
            panel.yMax = Mathf.Max(panel.y + 1f, actions.y);
        }
        var previewRight = panelOpen ? panel.x : rail.x;
        var preview = new Rect(0, 0, Mathf.Max(1f, previewRight), height);
        return (rail, panel, actions, preview);
    }

    void DrawGameWardrobeUI()
    {
        BeginWardrobeTooltipPass();
        InitWardrobeStyles(); var previousSkin = GUI.skin; GUI.skin = _wardrobeSkin;
        try
        {
            // Read the post-navigation state before drawing the panel and hit regions.
            var rail = WardrobeLayout(Screen.width, Screen.height, _wardrobePanelOpen, false).Rail;
            DrawWardrobeNavigation(rail);
            var layout = WardrobeLayout(Screen.width, Screen.height, _wardrobePanelOpen, WardrobeActionsVisible);
            WardrobePreviewActive = _wardrobePanelOpen;
            PreviewCenterXNormalized = _wardrobePanelOpen ? Mathf.Clamp(layout.Preview.center.x / Screen.width, .16f, .5f) : .5f;
            if (_wardrobePanelOpen && (_dbReady || WardrobeUtilityPageVisible)) DrawWardrobePage(layout.Panel);
            if (WardrobeActionsVisible) DrawWardrobeActions(layout.Actions);
            _wardrobeToolsRect = default;
            if (_sdMode || !IsSceneMvTab) DrawWardrobePreviewTools(layout.Preview);
            if (!_dbReady)
                GUI.Label(new Rect(layout.Preview.x + 8f, Mathf.Max(layout.Preview.y, _wardrobeToolsRect.yMax), 260, 35),
                    "正在准备游戏资源索引…", _wardrobeWhiteLabel);
            DrawSosPlayback(layout.Preview);
            DrawSosTimeline(layout.Preview);
            MvPreviewArea = null;
            if (_wardrobePanelOpen && !_sdMode && IsSceneMvTab && CharacterLoader.Instance?.IsLivePreview == true)
            {
                var top = _sosPlaybackRect.height > 0f ? _sosPlaybackRect.yMax : layout.Preview.y;
                var bottom = _sosTimelineRect.height > 0f ? _sosTimelineRect.y : layout.Preview.yMax;
                MvPreviewArea = Rect.MinMaxRect(layout.Preview.x, top, layout.Preview.xMax, Mathf.Max(top + 1f, bottom));
            }
            DrawExportToast(); UpdateWardrobePointer(layout.Panel, layout.Rail, layout.Actions);
            DrawWardrobeTooltip();
        }
        finally { GUI.skin = previousSkin; }
    }

    void DrawWardrobePage(Rect panel)
    {
        var settings = WardrobeSettingsVisible;
        var picker = WardrobeCharacterDrawerVisible;
        string title;
        if (settings) title = "导出与显示设置";
        else if (picker) title = "选择角色";
        else if (_sdMode) title = "Q 版 · " + RightTabs[_sdTab];
        else title = RightTabs[_rightTab];

        GUI.Box(panel, GUIContent.none, _panelStyle);
        var header = new Rect(panel.x + 12f, panel.y + 8f, panel.width - 24f, 28f);
        GUI.Label(new Rect(header.x, header.y, header.width - (settings || picker ? 40f : 0f), header.height), title, _headerStyle);
        if ((settings || picker) && GUI.Button(new Rect(header.xMax - 32f, header.y, 32f, header.height), "×", _segmentStyle))
        {
            _settingsOpen = false;
            _wardrobeCharacterDrawer = false;
            GUI.FocusControl(null);
        }

        DrawUiRect(new Rect(panel.x + 1f, header.yMax + 6f, panel.width - 2f, 1f), WorkspaceLine);
        var content = new Rect(header.x, header.yMax + 13f, header.width, Mathf.Max(1f, panel.yMax - header.yMax - 23f));
        if (settings) DrawWardrobeSettings(content);
        else if (picker) DrawWardrobeCharacters(content);
        else if (_sdMode) DrawSdPanel(content);
        else DrawRightPanel(content);
    }

    void DrawSosPlayback(Rect preview)
    {
        _sosPlaybackRect = default;
        var loader = CharacterLoader.Instance;
        if (_sdMode || WardrobeUtilityPageVisible || !IsSceneMvTab || loader?.IsLivePreview != true)
        {
            if (_sosGesture == SosTimelineGesture.Progress) ReleaseSosTimelineGrab(loader);
            return;
        }

        var width = _wardrobePanelOpen ? preview.width : Mathf.Min(preview.width, 394f);
        if (width < 168f) return;
        var timelineReady = loader.SosTimelineReady;
        var box = new Rect(preview.x, preview.y, width, timelineReady ? 85f : 70f);
        _sosPlaybackRect = box;
        GUI.Box(box, GUIContent.none, _workspaceDarkSurface);
        var description = loader.DescribeSosVideo();
        var firstLine = description.IndexOf('\n');
        var title = new Rect(box.x + 9, box.y + 4, box.width - 18, 17);
        GUI.Label(title, firstLine < 0 ? description : description[..firstLine], _workspacePlaybackLabel);
        if (firstLine >= 0)
        {
            var status = loader.IsHomeMvPreview ? (loader.SosTimelinePaused ? "已暂停" : "播放中") : description[(firstLine + 1)..];
            title.y += title.height;
            GUI.Label(title, status, _workspacePlaybackLabel);
        }
        var enabled = GUI.enabled;
        var recording = loader.MvRecorder?.ControlsPlayback == true;
        var orbit = Camera.main?.GetComponent<OrbitCamera>();
        var showCamera = timelineReady && orbit?.HasMvCamera == true;
        const float gap = 4f;
        var count = timelineReady ? (showCamera ? 4 : 3) : 2;
        var buttonWidth = Mathf.Min(124f, (box.width - 18f - gap * (count - 1)) / count);
        var button = new Rect(box.x + 9f, box.y + 39f, buttonWidth, 26f);
        GUI.enabled = enabled && timelineReady;
        var playLabel = recording ? "结束录制" : loader.SosTimelineResumeRequested ? "取消续播" : loader.SosTimelinePaused ? "继续播放" : "暂停";
        if (GUI.Button(button, playLabel, _segmentSelectedStyle))
        {
            if (recording) loader.MvRecorder.Stop();
            else loader.ToggleSosTimelinePause();
        }
        GUI.enabled = enabled;
        button.x += buttonWidth + gap;
        if (GUI.Button(button, "停止", _wardrobeRail))
            loader.ToggleSosStageVideo();
        if (timelineReady && enabled && !_exportBusy && !FbxExporter.IsExportBusy)
            DrawSosProgress(loader, new Rect(box.x + 10f, box.y + 66f, box.width - 20f, 16f));
        else if (_sosGesture == SosTimelineGesture.Progress)
            ReleaseSosTimelineGrab(loader);
        if (!timelineReady) return;
        button.x += buttonWidth + gap;
        if (GUI.Button(button, _sosTimelineOpen ? "收起时间轴" : "打开时间轴", _wardrobeRail))
        {
            _sosTimelineOpen = !_sosTimelineOpen;
            GUI.FocusControl(null);
        }
        if (showCamera)
        {
            button.x += buttonWidth + gap;
            GUI.enabled = enabled && !recording && !_exportBusy && !FbxExporter.IsExportBusy;
            if (GUI.Button(button, orbit.IsMvFreeFly ? "返回原镜头" : "自由相机",
                orbit.IsMvFreeFly ? _wardrobeRailSelected : _wardrobeRail))
            {
                orbit.ToggleMode();
                GUI.FocusControl(null);
            }
            GUI.enabled = enabled;
        }
    }

    void DrawWardrobeNavigation(Rect rail)
    {
        GUI.Box(rail, GUIContent.none, _workspaceDarkSurface);
        const float inset = 5f, divider = 12f;
        var x = rail.x + inset;
        var width = rail.width - inset * 2;
        var tabs = _sdMode ? SdTabOrder : WardrobeTabOrder;
        var count = tabs.Length + 3;
        var height = Mathf.Clamp((rail.height - inset * 2 - divider * 2) / count, 1f, 35f);
        var button = new Rect(x, rail.y + inset, width, height);
        if (GUI.Button(button, _wardrobePanelOpen ? "收起面板" : "展开面板", _wardrobeRail))
        {
            ToggleWardrobePanel();
            GUI.FocusControl(null);
        }

        var selectedTab = _sdMode ? _sdTab : _rightTab;
        button.y += height;
        if (DrawWorkspaceNavigationButton(button, "选择角色", WardrobeCharacterDrawerVisible))
        {
            ToggleWardrobeCharacterDrawer();
            GUI.FocusControl(null);
        }
        DrawUiRect(new Rect(x + 4, button.yMax + divider * .5f, width - 8, 1f), WorkspaceRailLine);
        button.y += divider;
        foreach (var tab in tabs)
        {
            button.y += height;
            if (!DrawWorkspaceNavigationButton(button, RightTabs[tab], WardrobeCategoryVisible && selectedTab == tab))
                continue;
            OpenWardrobeNavigationTab(tab);
            GUI.FocusControl(null);
        }
        button.y = rail.yMax - inset - height;
        DrawUiRect(new Rect(x + 4, button.y - divider * .5f, width - 8, 1f), WorkspaceRailLine);
        if (DrawWorkspaceNavigationButton(button, "导出 / 设置", WardrobeSettingsVisible))
        {
            ToggleWardrobeSettings();
            GUI.FocusControl(null);
        }
    }

    bool DrawWorkspaceNavigationButton(Rect rect, string label, bool active)
    {
        var clicked = GUI.Button(rect, label, active ? _wardrobeRailSelected : _wardrobeRail);
        if (active) DrawUiRect(new Rect(rect.x, rect.y, 2f, rect.height), WardrobeCyan);
        return clicked;
    }

    void ToggleWardrobePanel() => _wardrobePanelOpen = !_wardrobePanelOpen;

    void ToggleWardrobeCharacterDrawer()
    {
        _wardrobeCharacterDrawer = !WardrobeCharacterDrawerVisible;
        _wardrobePanelOpen = true;
        _settingsOpen = false;
    }

    void ToggleWardrobeSettings()
    {
        _settingsOpen = !WardrobeSettingsVisible;
        _wardrobeCharacterDrawer = false;
        _wardrobePanelOpen = true;
    }

    void OpenWardrobeNavigationTab(int tab)
    {
        if (_sdMode) SetSdTab(tab);
        else SetWardrobeTab(tab);
        _wardrobePanelOpen = true;
        _wardrobeCharacterDrawer = false;
        _settingsOpen = false;
    }

    void DrawWardrobeActions(Rect rect)
    {
        GUI.Box(rect, GUIContent.none, _toolbarStyle);
        var busy = _exportBusy || FbxExporter.IsExportBusy; var model = CharacterLoader.Instance?.CurrentModel;
        var sceneModel = _rightTab == ScenePartsTab;
        var title = sceneModel ? "部件导出" : string.IsNullOrEmpty(_selectedChar) ? "请选择角色" : CharacterDatabase.CharIdToName(_selectedChar);
        var buttonWidth = Mathf.Min(156f, rect.width * .46f);
        var detailsWidth = Mathf.Max(1f, rect.width - buttonWidth - 38f);
        GUI.Label(new Rect(rect.x + 14, rect.y + 5, detailsWidth, 24), title, _workspaceClippedLabel);
        GUI.Label(new Rect(rect.x + 14, rect.y + 29, detailsWidth, 18), busy ? FbxExporter.ProgressPhase : _outfitLoadStatus ?? "Blender / FBX · 游戏材质", _smallStyle);
        var enabled = GUI.enabled; GUI.enabled = enabled && !busy && !IsCharacterLoadPending && (sceneModel ? CharacterLoader.Instance?.IsSceneModelPreview == true && !CharacterLoader.Instance.IsSceneLoadPending : model != null);
        var exportLabel = busy ? $"{FbxExporter.Progress01 * 100:0}%" : sceneModel ? "导出模型" :
            FbxExporter.ShouldExportAnimation(model) ? "导出模型和动作" : "导出 T-Pose";
        if (GUI.Button(new Rect(rect.xMax - buttonWidth - 12, rect.y + 10, buttonWidth, 35), exportLabel, _workspaceExportButton))
        { if (sceneModel) ExportCurrentSceneFbx(); else ExportCurrentModelFbx(); }
        GUI.enabled = enabled;
        if (busy) DrawUiRect(new Rect(rect.x, rect.yMax - 3, rect.width * Mathf.Clamp01(FbxExporter.Progress01), 3), WardrobeCyan);
    }

    void DrawWardrobePreviewTools(Rect preview)
    {
        var orbit = Camera.main?.GetComponent<OrbitCamera>();
        var showStop = !_sdMode && !IsSceneTab(_rightTab) && AnimationPlayer.Instance != null && !string.IsNullOrEmpty(_playingAnim);
        var count = showStop ? 4 : 3;
        var width = Mathf.Clamp((preview.width - 14 - (count - 1) * 4) / count, 1, 82);
        _wardrobeToolsRect = new Rect(preview.x, preview.y, preview.width, 43f);
        GUI.Box(_wardrobeToolsRect, GUIContent.none, _workspaceDarkSurface);
        var button = new Rect(preview.x + 7f, preview.y + 8f, width, 27f);
        if (GUI.Button(button, "重置视角", _wardrobeRail)) orbit?.Reset();
        button.x += width + 4;
        var isFree = orbit != null && orbit.CurrentMode == OrbitCamera.Mode.FreeFly;
        if (GUI.Button(button, isFree ? "环绕相机" : "自由相机", isFree ? _wardrobeRailSelected : _wardrobeRail))
            orbit?.ToggleMode();
        button.x += width + 4;
        if (GUI.Button(button, "日志", _wardrobeRail)) PrismInGameLogConsole.Toggle();
        button.x += width + 4;
        if (showStop && GUI.Button(button, "停止动画", _wardrobeRail)) AnimationPlayer.Instance.Stop();
    }

    void DrawWardrobeCharacters(Rect rect)
    {
        var enabled = GUI.enabled;
        GUI.enabled = enabled && CanChangeWardrobeCharacter;
        if (GUI.Button(new Rect(rect.x, rect.y, 102, 28), "普通 3D", _sdMode ? _segmentStyle : _segmentSelectedStyle))
            RequestWardrobeCharacterMode(false);
        if (GUI.Button(new Rect(rect.x + 108, rect.y, 102, 28), "SD / Q 版", _sdMode ? _segmentSelectedStyle : _segmentStyle))
            RequestWardrobeCharacterMode(true);
        GUI.enabled = enabled;

        var searchRect = new Rect(rect.x, rect.y + 38, rect.width, 32);
        GUI.SetNextControlName("WardrobeCharacterSearch");
        var search = GUI.TextField(searchRect, _characterSearch, _searchStyle);
        if (string.IsNullOrEmpty(search) && GUI.GetNameOfFocusedControl() != "WardrobeCharacterSearch")
            GUI.Label(searchRect, "搜索角色名或编号", _workspaceSearchPrompt);
        if (search != _characterSearch) _charScroll = Vector2.zero;
        _characterSearch = search;
        var items = WardrobeCharacterRows().Where(row => MatchesCharacterSearch(row.Id)).ToList();
        GUI.Label(new Rect(rect.x + 2f, rect.y + 77f, rect.width, 22f), $"{items.Count} 位角色", _smallStyle);
        var viewport = new Rect(rect.x, rect.y + 103, rect.width, Mathf.Max(1f, rect.height - 103));
        const int rowHeight = 32;
        _charScroll.y = Mathf.Clamp(_charScroll.y, 0f, Mathf.Max(0f, items.Count * rowHeight - viewport.height));
        _charScroll = GUI.BeginScrollView(viewport, _charScroll, new Rect(0, 0, viewport.width - 18, items.Count * rowHeight));
        var canSelect = enabled && CanChangeWardrobeCharacter;
        for (var i = 0; i < items.Count; i++)
        {
            var y = i * rowHeight;
            if (y + rowHeight < _charScroll.y || y > _charScroll.y + viewport.height) continue;
            var (id, head) = items[i];
            var selected = _sdMode ? head.id == _sdId : id == _selectedChar;
            var available = head?.available ?? true;
            var label = $"{id.PadLeft(2, '0')}   {CharacterDatabase.CharIdToName(id)}";
            if (!available) label += " · 本机资源不完整";
            GUI.enabled = canSelect && available;
            var row = new Rect(1, y, viewport.width - 21, rowHeight - 1);
            if (GUI.Button(row, label, selected ? _workspaceSelectedRow : _workspaceListRow))
                SelectWardrobeCharacter(id, head);
            DrawUiRect(new Rect(row.x, row.yMax, row.width, 1f), WorkspaceLine);
        }
        GUI.enabled = enabled;
        if (items.Count == 0 && _dbReady) GUI.Label(new Rect(4, 0, viewport.width - 24, 32), "没有匹配的角色", _smallStyle);
        GUI.EndScrollView();
    }

    IEnumerable<(string Id, PrismSdPreview.Part Head)> WardrobeCharacterRows() => _sdMode
        ? _sdHeads.Select(head => (head.id.TrimStart('0'), head))
        : _charIds.Select(id => (id, (PrismSdPreview.Part)null));

    bool CanChangeWardrobeCharacter => _dbReady && !IsCharacterLoadPending && !_exportBusy &&
        !FbxExporter.IsExportBusy && _sdRoutine == null && _sdPending == null && !_sdModeChange.HasValue;

    void RequestWardrobeCharacterMode(bool sd)
    {
        if (sd != _sdMode && CanChangeWardrobeCharacter) _sdModeChange = sd;
    }

    void SelectWardrobeCharacter(string id, PrismSdPreview.Part head)
    {
        if (!CanChangeWardrobeCharacter) return;
        if (_sdMode)
        {
            if (head?.available != true) return;
            SelectSdCharacter(head);
        }
        else QueueCharacterSelection(id);
        _wardrobeCharacterDrawer = false;
    }

    void DrawWardrobeBodyList(float width, float height)
    {
        var compact = width < 382f;
        var query = WorkspaceSearch("搜索服装名称或编号", "WardrobeBodySearch", _bodySearch);
        if (query != _bodySearch) _bodyScroll = Vector2.zero;
        _bodySearch = query;
        GUILayout.Space(6);
        GUILayout.BeginHorizontal();
        for (var source = 0; source < 2; source++)
            if (GUILayout.Button(source == 0 ? "套装" : "服装预览",
                source == _bodySourceTab ? _segmentSelectedStyle : _segmentStyle, GUILayout.Height(28)))
                _bodySourceTab = source;
        if (compact)
        {
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
        }
        if (GUILayout.Button("仅已穿戴", _wardrobeEquippedOnly ? _segmentSelectedStyle : _segmentStyle, GUILayout.Height(28)))
            _wardrobeEquippedOnly = !_wardrobeEquippedOnly;
        if (GUILayout.Button(_wardrobeDescending ? "倒序 ↓" : "原序 ↑", _segmentStyle, GUILayout.Height(28)))
            _wardrobeDescending = !_wardrobeDescending;
        if (GUILayout.Button(_bodyVisible ? "显示中" : "已隐藏", _segmentStyle, GUILayout.Height(28)))
        {
            _bodyVisible = !_bodyVisible;
            if (CharacterLoader.Instance != null) CharacterLoader.Instance.BodyVisible = _bodyVisible;
        }
        GUILayout.EndHorizontal(); GUILayout.Space(8);
        var toolbarHeight = compact ? 102 : 72;
        if (_bodySourceTab == 1) { DrawBodyPreviewList(height - toolbarHeight, width); return; }
        var filtered = Enumerable.Range(0, _bodies.Count).Where(i => MatchesResourceSearch(_bodies[i], _bodySearch) && (!_wardrobeEquippedOnly || i == _selectedBody)).ToList();
        if (_wardrobeDescending) filtered.Reverse();
        var area = GUILayoutUtility.GetRect(GUIContent.none, GUIStyle.none, GUILayout.ExpandWidth(true), GUILayout.Height(Mathf.Max(55, height - toolbarHeight - 24)));
        const float rowHeight = WardrobeOutfitRowHeight; var innerWidth = area.width - 18;
        PushWardrobeTooltipClip(area);
        _bodyScroll = GUI.BeginScrollView(area, _bodyScroll, new Rect(0, 0, innerWidth, filtered.Count * rowHeight));
        // Only visible cards request thumbnails; never enqueue a whole wardrobe.
        var first = Mathf.Max(0, Mathf.FloorToInt(_bodyScroll.y / rowHeight)); var last = Mathf.Min(filtered.Count, Mathf.CeilToInt((_bodyScroll.y + area.height) / rowHeight) + 1);
        for (var row = first; row < last; row++) DrawWardrobeOutfitCard(new Rect(0, row * rowHeight, innerWidth, rowHeight - 8), filtered[row]);
        GUI.EndScrollView(); PopWardrobeTooltipClip(); GUILayout.Label($"{filtered.Count} 套服装", _smallStyle);
    }

    void DrawWardrobeOutfitCard(Rect rect, int index)
    {
        DrawVerifiedWardrobeOutfitCard(rect, index);
    }

    void DrawWardrobeSettings(Rect rect)
    {
        GUILayout.BeginArea(rect);
        _wardrobeSettingsScroll = GUILayout.BeginScrollView(_wardrobeSettingsScroll);
        GUILayout.Label("预览", _workspaceSection, GUILayout.Height(26));
        var orbit = Camera.main?.GetComponent<OrbitCamera>();
        if (orbit != null) orbit.SkyboxEnabled = GUILayout.Toggle(orbit.SkyboxEnabled, "显示天空盒（原场景优先）", _toggleStyle, GUILayout.Height(25));
        var loader = CharacterLoader.Instance;
        if (loader != null && loader.HasCostumeFacePaint)
        {
            loader.CostumeFacePaintVisible = GUILayout.Toggle(loader.CostumeFacePaintVisible, "显示服装自带的脸部涂装", _toggleStyle, GUILayout.Height(25));
        }
        GUILayout.Space(12);
        GUILayout.Label("模型与动画", _workspaceSection, GUILayout.Height(26));
        DrawExportAnimationSetting();
        FbxExporter.BakePhysics = GUILayout.Toggle(FbxExporter.BakePhysics, "烘焙头发、裙摆和配件物理动画", _toggleStyle, GUILayout.Height(25));
        GUILayout.Label("导出质量", _smallStyle, GUILayout.Height(21));
        GUILayout.BeginHorizontal();
        var preset = GetExportPreset();
        for (var i = 0; i < 3; i++)
            if (GUILayout.Button(i == 0 ? "快速" : i == 1 ? "标准 · 30 fps" : "高质量 · 60 fps",
                i == preset ? _segmentSelectedStyle : _segmentStyle, GUILayout.Height(32))) ApplyExportPreset(i);
        GUILayout.EndHorizontal();
        GUILayout.Space(12);
        GUILayout.Label("导出目录", _workspaceSection, GUILayout.Height(26));
        FbxExporter.UseDefaultOutputPath = GUILayout.Toggle(FbxExporter.UseDefaultOutputPath, "使用桌面默认导出目录", _toggleStyle, GUILayout.Height(28));
        GUILayout.BeginHorizontal();
        if (!FbxExporter.UseDefaultOutputPath)
            FbxExporter.CustomOutputFolder = GUILayout.TextField(FbxExporter.CustomOutputFolder ?? "", _searchStyle, GUILayout.Height(32));
        else GUILayout.Label(FbxExporter.OutputFolder, SceneStatusStyle, GUILayout.MinHeight(32), GUILayout.ExpandWidth(true));
        if (GUILayout.Button("打开目录", _segmentStyle, GUILayout.Width(84), GUILayout.Height(32))) OpenExportFolder();
        GUILayout.EndHorizontal();
        GUILayout.Space(10);
        GUILayout.Label("游戏资源 · " + BundleManager.Instance?.EffectiveBundleRoot, SceneStatusStyle);
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    string WorkspaceSearch(string hint, string controlName, string value)
    {
        GUI.SetNextControlName(controlName);
        var query = GUILayout.TextField(value ?? "", _searchStyle, GUILayout.Height(32), GUILayout.ExpandWidth(true));
        if (Event.current.type == EventType.Repaint && string.IsNullOrEmpty(query) &&
            GUI.GetNameOfFocusedControl() != controlName)
            GUI.Label(GUILayoutUtility.GetLastRect(), hint, _workspaceSearchPrompt);
        return query;
    }

    void UpdateWardrobePointer(Rect panel, Rect rail, Rect actions)
    {
        var p = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
        PointerOverUi = (_wardrobePanelOpen && panel.Contains(p)) || rail.Contains(p) ||
            actions.Contains(p) || _wardrobeToolsRect.Contains(p) ||
            _sosPlaybackRect.Contains(p) ||
            _sosTimelineRect.Contains(p) || _sosTimelineGrab != 0 ||
            (!string.IsNullOrEmpty(_toastMessage) && GetExportToastRect().Contains(p));
    }

    void UpdateWardrobeFacing()
    {
        if (string.IsNullOrEmpty(_selectedChar) || IsCharacterLoadPending || _wardrobeFacingCharacter == _selectedChar) return;
        var head = CharacterLoader.Instance?.CurrentHead;
        if (head == null) return;
        var face = head.GetComponentsInChildren<Renderer>(true).FirstOrDefault(r => r != null && string.Equals(r.name, "face", System.StringComparison.OrdinalIgnoreCase));
        if (face == null) return;
        Camera.main?.GetComponent<OrbitCamera>()?.SetCharacterFacing(face.transform.forward);
        _wardrobeFacingCharacter = _selectedChar;
    }

    void DrawItemPlaceholderGlyph(Rect rect, bool hairAttachment, Color color)
    {
        if (!_itemPlaceholderGlyphs.TryGetValue(hairAttachment, out var texture))
        {
            const int size = 64;
            var pixels = new Color[size * size];
            for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var p = new Vector2((x + .5f) / size * 2 - 1, (y + .5f) / size * 2 - 1);
                var ax = Mathf.Abs(p.x);
                var ay = Mathf.Abs(p.y);
                var r = p.magnitude;
                var on = hairAttachment
                    ? (r < .78f && r > .58f && p.y > -.15f) || (ax > .52f && ax < .78f && p.y > -.8f && p.y < .2f) || (p.y > .12f && p.y < .56f && Mathf.Abs(p.x + p.y * .4f) < .09f)
                    : Mathf.Abs((p - new Vector2(-.38f, 0)).magnitude - .27f) < .055f || Mathf.Abs((p - new Vector2(.38f, 0)).magnitude - .27f) < .055f || (ax < .12f && ay < .04f);
                pixels[y * size + x] = new Color(1, 1, 1, on ? 1 : 0);
            }
            texture = WardrobePixels(size, size, pixels);
            _itemPlaceholderGlyphs[hairAttachment] = texture;
        }
        var previous = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, texture, ScaleMode.ScaleToFit);
        GUI.color = previous;
    }

    void OnDisable()
    {
        _sdModeChange = null;
        if (_sdMode) SetSdMode(false);
        if (_wardrobeLighting.IsActive) ApplyPreviewLight();
        MvPreviewArea = null;
        PreviewCenterXNormalized = .5f; WardrobePreviewActive = false; PointerOverUi = false;
    }
    void OnDestroy() { foreach (var texture in _wardrobeTextures) if (texture != null) Destroy(texture); if (_wardrobeSkin != null) Destroy(_wardrobeSkin); }
}
