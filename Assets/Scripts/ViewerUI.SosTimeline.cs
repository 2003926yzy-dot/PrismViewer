using System;
using UnityEngine;

public sealed partial class ViewerUI
{
    const int SosFps = PrismSosOpeningMotion.FrameRate;
    enum SosTimelineGesture { None, Timeline, Progress, Pan }

    bool _sosTimelineOpen = true;
    bool _sosFollowPlayhead = true, _sosResumeAfterGrab;
    SosTimelineGesture _sosGesture;
    int _sosTimelineGrab;
    float _sosGrabOffset, _sosPanX;
    double _sosDragTime, _sosViewStart;
    double _sosViewSpan, _sosViewDuration;
    string _sosTimelineKey;
    Rect _sosTimelineRect;
    GUIStyle _sosTrackLabel, _sosRulerLabel;

    void DrawSosTimeline(Rect preview)
    {
        _sosTimelineRect = default;
        var loader = CharacterLoader.Instance;
        if (_sdMode || WardrobeUtilityPageVisible || !IsSceneMvTab || !_sosTimelineOpen || !GUI.enabled ||
            _exportBusy || FbxExporter.IsExportBusy || loader?.SosTimelineReady != true)
        {
            if (_sosGesture is SosTimelineGesture.Timeline or SosTimelineGesture.Pan) ReleaseSosTimelineGrab(loader);
            if (loader?.SosTimelineReady != true) _sosTimelineKey = null;
            return;
        }
        var duration = loader.LiveDuration;
        if (_sosTimelineKey != loader.ActiveLiveKey)
        {
            _sosTimelineKey = loader.ActiveLiveKey;
            _sosViewDuration = duration;
            ResetSosTimelineView();
        }
        var screenClips = loader.SoloScreenClips;
        var showScreen = loader.IsSosVideoMode || screenClips is { Length: > 0 };
        var showAudio = loader.LiveAudioDuration > 0d;
        var timelineHeight = 132f + (showScreen ? 22f : 0f) + (showAudio ? 22f : 0f);
        var availableForImage = preview.yMax - timelineHeight - Mathf.Max(preview.y, _sosPlaybackRect.yMax);
        if (preview.width < 232f || preview.height < 332f || _wardrobePanelOpen && availableForImage < 132f)
        {
            if (_sosGesture is SosTimelineGesture.Timeline or SosTimelineGesture.Pan) ReleaseSosTimelineGrab(loader);
            return;
        }
        _sosTrackLabel ??= new GUIStyle(_wardrobeWhiteLabel) { fontSize = 11, wordWrap = false, clipping = TextClipping.Clip };
        _sosRulerLabel ??= new GUIStyle(_sosTrackLabel) { fontSize = 10 };
        var box = _sosTimelineRect = new Rect(preview.x, preview.yMax - timelineHeight, preview.width, timelineHeight);
        GUI.Box(box, GUIContent.none, _workspaceDarkSurface);
        var row = box.y + 7f;
        var x = box.x + 9f;
        var time = SosTimelineTime(loader);
        var enabled = GUI.enabled;
        GUI.enabled = enabled && loader.MvRecorder?.ControlsPlayback != true;
        var buttonLabel = loader.SosTimelineResumeRequested ? "取消" : loader.SosTimelinePaused ? "播放" : "暂停";
        if (GUI.Button(new Rect(x, row, 40, 24), buttonLabel, _segmentSelectedStyle)) loader.ToggleSosTimelinePause();
        if (GUI.Button(new Rect(x + 43, row, 36, 24), "−1 帧", _wardrobeRail)) StepSosFrame(loader, time, -1);
        if (GUI.Button(new Rect(x + 82, row, 36, 24), "+1 帧", _wardrobeRail)) StepSosFrame(loader, time, 1);
        GUI.enabled = enabled;
        var right = box.xMax - 8f;
        if (GUI.Button(new Rect(right - 40f, row, 40, 24), "总览", _wardrobeRail)) ResetSosTimelineView();
        if (GUI.Button(new Rect(right - 68f, row, 24, 24), "+", _wardrobeRail)) ZoomSosTimeline(time, .5d);
        if (GUI.Button(new Rect(right - 96f, row, 24, 24), "−", _wardrobeRail)) ZoomSosTimeline(time, 2d);

        var trackLabelWidth = box.width < 335f ? 46f : 62f;
        var area = new Rect(box.x + trackLabelWidth + 12f, box.y + 39f, box.width - trackLabelWidth - 22f, 107f);
        var track = new Rect(area.x, area.y + 22f, area.width, 19f);
        var screen = new Rect(area.x, track.y + 22f, area.width, 19f);
        var body = new Rect(area.x, showScreen ? screen.y + 22f : screen.y, area.width, 19f);
        var audio = new Rect(area.x, body.y + 22f, area.width, 19f);
        GUI.Label(new Rect(x, track.y, trackLabelWidth, 19), "镜头", _sosTrackLabel);
        if (showScreen) GUI.Label(new Rect(x, screen.y, trackLabelWidth, 19), "台屏", _sosTrackLabel);
        GUI.Label(new Rect(x, body.y, trackLabelWidth, 19), "角色", _sosTrackLabel);
        if (showAudio) GUI.Label(new Rect(x, audio.y, trackLabelWidth, 19), "音轨", _sosTrackLabel);
        var hit = new Rect(area.x, area.y, area.width, (showAudio ? audio.yMax : body.yMax) - area.y);
        HandleSosTimelineInput(loader, hit, time, SosTimelineGesture.Timeline);
        time = SosTimelineTime(loader);
        if (_sosFollowPlayhead && _sosGesture != SosTimelineGesture.Timeline &&
            (time < _sosViewStart || time > _sosViewStart + _sosViewSpan))
            _sosViewStart = Math.Clamp(time - _sosViewSpan * .2d, 0d, duration - _sosViewSpan);

        if (Event.current.type == EventType.Repaint)
        {
            DrawUiRect(hit, MvPreviewMatte);
            var spacing = _sosViewSpan > 90 ? 30 : _sosViewSpan > 38 ? 10 : _sosViewSpan > 16 ? 5 : 2;
            if (area.width * spacing / _sosViewSpan < 38) spacing *= 2;
            for (var tick = Math.Ceiling(_sosViewStart / spacing) * spacing;
                tick < _sosViewStart + _sosViewSpan; tick += spacing)
            {
                var tx = SosTimeX(area, tick);
                DrawUiRect(new Rect(tx, hit.y + 15, 1, hit.height - 15), new Color(.28f, .31f, .36f));
                if (tx + 36 < area.xMax)
                    GUI.Label(new Rect(tx + 2, area.y, 35, 16), $"{(int)tick / 60}:{(int)tick % 60:00}", _sosRulerLabel);
            }
            for (var i = 0; i < loader.SosCameraCount; i++)
            {
                var end = i + 1 < loader.SosCameraCount ? loader.SosCutStart(i + 1) : duration;
                DrawSosTrackClip(track, loader.SosCutStart(i), end, (i + 1).ToString(),
                    i == loader.SosCameraIndex ? new Color(.29f, .49f, .70f) :
                    i % 2 == 0 ? new Color(.29f, .36f, .46f) : new Color(.32f, .41f, .52f));
            }
            if (screenClips != null)
            {
                foreach (var clip in screenClips)
                    DrawSosTrackClip(screen, clip.start, Math.Min(clip.end, duration), clip.title, new Color(.41f, .35f, .50f));
            }
            else if (loader.IsSosVideoMode) DrawSosScreenTrack(screen, duration);
            if (loader.IsLocalMvPreview || loader.IsHomeMvPreview)
                DrawSosTrackClip(track, 0, duration, "演出相机", new Color(.29f, .36f, .46f));
            var performers = loader.IsHomeMvPreview ? "主界面待机动作" :
                loader.IsLocalMvPreview ? $"{loader.LocalMvPerformerCount} 个演出位" : "角色动作 / 口型";
            DrawSosTrackClip(body, 0, duration, performers, new Color(.29f, .42f, .39f));
            if (showAudio)
                DrawSosTrackClip(audio, 0, Math.Min(loader.LiveAudioDuration, duration), "歌曲音轨", new Color(.45f, .37f, .28f));
            var px = SosTimeX(area, time);
            if (px >= area.x && px <= area.xMax)
            {
                var gripX = Mathf.Clamp(px - 5, area.x, area.xMax - 10);
                DrawUiRect(new Rect(Mathf.Clamp(px - 1, area.x, area.xMax - 2), area.y + 16, 2, hit.height - 16), WardrobeCyan);
                DrawUiRect(new Rect(gripX, area.y + 13, 10, 6), WardrobeCyan);
            }
        }
        var frame = (int)Math.Round(time * SosFps);
        var status = IsSosScrubbing ? "拖动中" : loader.SosTimelineVideoPending ? "台屏定位中…" :
            loader.SosTimelinePaused ? "已暂停" : "播放中";
        GUI.Label(new Rect(x, box.yMax - 20, box.width - 16, 18),
            $"{frame / (SosFps * 60):00}:{frame / SosFps % 60:00}.{frame % SosFps:00}   帧 {frame}   ·   {status}", _sosTrackLabel);
    }

    void DrawSosScreenTrack(Rect screen, double duration)
    {
        var changes = PrismSosStageVideo.ScreenChanges;
        for (var i = 0; i < changes.Count; i++)
        {
            var value = changes[i].Screen;
            DrawSosTrackClip(screen, PrismSosStageVideo.ScreenChangeTime(i),
                i + 1 < changes.Count ? PrismSosStageVideo.ScreenChangeTime(i + 1) : duration,
                value == PrismSosStageVideo.Surface.None ? i == 0 ? "开场" : i == changes.Count - 1 ? "无文件视频" : "间隔" : $"视频 {value}",
                value == PrismSosStageVideo.Surface.A ? new Color(.41f, .35f, .50f) :
                value == PrismSosStageVideo.Surface.B ? new Color(.34f, .30f, .43f) : new Color(.24f, .26f, .31f));
        }
    }

    void DrawSosProgress(CharacterLoader loader, Rect track)
    {
        var time = SosTimelineTime(loader);
        HandleSosTimelineInput(loader, track, time, SosTimelineGesture.Progress);
        if (Event.current.type != EventType.Repaint) return;
        var progress = track.width * (float)(SosTimelineTime(loader) / loader.LiveDuration);
        var y = track.center.y - 1.5f;
        DrawUiRect(new Rect(track.x, y, track.width, 3), new Color(.68f, .73f, .76f, .55f));
        DrawUiRect(new Rect(track.x, y, progress, 3), WardrobeCyan);
        var gripX = Mathf.Clamp(track.x + progress - 4, track.x, track.xMax - 8);
        DrawUiRect(new Rect(gripX, track.center.y - 4, 8, 8), WardrobeCyan);
    }

    void HandleSosTimelineInput(CharacterLoader loader, Rect track, double time, SosTimelineGesture target)
    {
        if (loader.MvRecorder?.ControlsPlayback == true) return;
        var timeline = target == SosTimelineGesture.Timeline;
        var duration = loader.LiveDuration;
        var id = GUIUtility.GetControlID(0x53a710 + (int)target, FocusType.Keyboard, track);
        var e = Event.current;
        var panning = _sosGesture == SosTimelineGesture.Pan;
        if (_sosTimelineGrab == id && (GUIUtility.hotControl != id ||
            e.type == EventType.Repaint && (!Application.isFocused || !Input.GetMouseButton(panning ? 2 : 0))))
            ReleaseSosTimelineGrab(loader);
        if (HandleSosCameraShortcut(e, id)) return;

        switch (e.GetTypeForControl(id))
        {
            case EventType.MouseDown when GUI.enabled && GUIUtility.hotControl == 0 && _sosTimelineGrab == 0 &&
                (e.button == 0 || timeline && e.button == 2) && track.Contains(e.mousePosition):
                GUIUtility.hotControl = _sosTimelineGrab = id;
                if (e.button == 2)
                {
                    _sosGesture = SosTimelineGesture.Pan;
                    _sosPanX = e.mousePosition.x;
                    _sosFollowPlayhead = false;
                }
                else
                {
                    GUIUtility.keyboardControl = id;
                    _sosGesture = target;
                    _sosResumeAfterGrab = !loader.SosTimelinePaused || loader.SosTimelineResumeRequested;
                    _sosFollowPlayhead = true;
                    var playhead = timeline ? SosTimeX(track, time) : track.x + (float)(time / duration) * track.width;
                    var offset = e.mousePosition.x - playhead;
                    _sosGrabOffset = playhead >= track.x && playhead <= track.xMax && Mathf.Abs(offset) <= 5 ? offset : 0;
                    _sosDragTime = SosPointerTime(track, e.mousePosition.x, timeline, duration);
                    loader.SeekSosTimeline(_sosDragTime, true);
                }
                e.Use();
                break;
            case EventType.MouseDrag when _sosTimelineGrab == id:
                if (panning)
                {
                    var shift = (_sosPanX - e.mousePosition.x) / track.width * _sosViewSpan;
                    _sosViewStart = Math.Clamp(_sosViewStart + shift, 0d, duration - _sosViewSpan);
                    _sosPanX = e.mousePosition.x;
                }
                else
                {
                    var next = SosPointerTime(track, e.mousePosition.x, timeline, duration);
                    if (next != _sosDragTime)
                    {
                        _sosDragTime = next;
                        loader.SeekSosTimeline(next, true);
                    }
                }
                e.Use();
                break;
            case EventType.MouseUp when _sosTimelineGrab == id && e.button == (panning ? 2 : 0):
                if (!panning) _sosDragTime = SosPointerTime(track, e.mousePosition.x, timeline, duration);
                ReleaseSosTimelineGrab(loader);
                e.Use();
                break;
            case EventType.ScrollWheel when timeline && _sosTimelineGrab == 0 && track.Contains(e.mousePosition):
                _sosFollowPlayhead = false;
                ZoomSosTimeline(_sosViewStart + (e.mousePosition.x - track.x) / track.width * _sosViewSpan,
                    Math.Pow(1.25d, e.delta.y));
                e.Use();
                break;
            case EventType.KeyDown when GUIUtility.keyboardControl == id && _sosTimelineGrab == 0:
                if (e.keyCode == KeyCode.Space) loader.ToggleSosTimelinePause();
                else if (e.keyCode == KeyCode.LeftArrow) StepSosFrame(loader, time, -1);
                else if (e.keyCode == KeyCode.RightArrow) StepSosFrame(loader, time, 1);
                else if (e.keyCode == KeyCode.Home) loader.SeekSosTimeline(0d, false);
                else if (e.keyCode == KeyCode.End) loader.SeekSosTimeline(duration, false);
                else break;
                _sosFollowPlayhead = true;
                e.Use();
                break;
        }
    }

    bool HandleSosCameraShortcut(Event e, int id)
    {
        const EventModifiers modifiers = EventModifiers.Shift | EventModifiers.Control | EventModifiers.Alt | EventModifiers.Command;
        if (e.type is not (EventType.KeyDown or EventType.KeyUp) || e.keyCode != KeyCode.Tab ||
            (e.modifiers & modifiers) != 0 || GUIUtility.keyboardControl != id || _sosTimelineGrab != 0 ||
            Camera.main?.GetComponent<OrbitCamera>() is not { HasMvCamera: true } orbit)
            return false;

        // Switch on release. The timeline keeps focus through the press and any
        // key repeats, then gives it back to the viewport for camera movement.
        if (e.type == EventType.KeyUp && orbit.SetMvFreeFly(!orbit.IsMvFreeFly))
            GUIUtility.keyboardControl = 0;
        e.Use();
        return true;
    }

    void ReleaseSosTimelineGrab(CharacterLoader loader)
    {
        if (_sosTimelineGrab == 0) return;
        if (GUIUtility.hotControl == _sosTimelineGrab) GUIUtility.hotControl = 0;
        if (IsSosScrubbing && loader?.SosTimelineReady == true)
            loader.SeekSosTimeline(_sosDragTime, false, _sosResumeAfterGrab);
        _sosTimelineGrab = 0;
        _sosGesture = SosTimelineGesture.None;
    }

    bool IsSosScrubbing => _sosGesture is SosTimelineGesture.Timeline or SosTimelineGesture.Progress;
    double SosTimelineTime(CharacterLoader loader) => IsSosScrubbing ? _sosDragTime : loader.SosVideoSeconds;

    void ResetSosTimelineView()
    {
        _sosViewStart = 0d;
        _sosViewSpan = _sosViewDuration;
        _sosFollowPlayhead = true;
    }

    void ZoomSosTimeline(double anchor, double factor)
    {
        var relative = Math.Clamp((anchor - _sosViewStart) / _sosViewSpan, 0d, 1d);
        _sosViewSpan = Math.Clamp(_sosViewSpan * factor, Math.Min(2d, _sosViewDuration), _sosViewDuration);
        _sosViewStart = Math.Clamp(anchor - relative * _sosViewSpan, 0d, _sosViewDuration - _sosViewSpan);
    }

    void StepSosFrame(CharacterLoader loader, double time, int delta)
    {
        _sosFollowPlayhead = true;
        loader.SeekSosTimeline((Math.Round(time * SosFps) + delta) / SosFps, false);
    }

    double SosPointerTime(Rect r, float x, bool timeline, double duration)
    {
        var position = Mathf.Clamp01((x - _sosGrabOffset - r.x) / r.width);
        var time = timeline ? _sosViewStart + position * _sosViewSpan : position * duration;
        if (time >= duration) return duration;
        return Math.Round(time * SosFps) / SosFps;
    }

    float SosTimeX(Rect r, double time) => r.x + (float)((time - _sosViewStart) / _sosViewSpan) * r.width;

    void DrawSosTrackClip(Rect row, double start, double end, string label, Color color)
    {
        var left = Mathf.Max(row.x, SosTimeX(row, start));
        var right = Mathf.Min(row.xMax, SosTimeX(row, end));
        if (right - left <= 1) return;
        DrawUiRect(new Rect(left, row.y, right - left - 1, row.height), color);
        if (right - left > 17)
            GUI.Label(new Rect(left + 3, row.y, right - left - 5, row.height), label, _sosTrackLabel);
    }
}
