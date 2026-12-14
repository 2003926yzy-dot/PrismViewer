using System;
using System.Collections;
using System.IO;
using UnityEngine;

public sealed partial class CharacterLoader
{
    Coroutine _sosVideoRequest;
    PrismSosStageVideo _sosVideo;
    PrismStageMedia _liveMedia;
    PrismLiveCatalog.Row _soloLive;
    PrismStageVideoSession _soloScreens;
    PrismSosOpeningMotion.Sequence _sosSequence;
    PrismSosGaze _sosGaze;
    PrismLiveAudioSession _liveAudio;
    GameObject _liveHiddenPerformer;
    bool _exportingLive;
    int _sosVideoOwner = -1;
    bool _sosPaused, _sosScrubbing, _sosResumeRequested, _sosVideoSynchronized;
    internal bool IsViewingSosStage => CurrentSceneBundleName == PrismMvStageCamera.SosBundle;
    internal MeshRenderer ActiveSosOpeningScreen => _sosStageScreen?.ActiveOpeningScreen;

    internal bool IsLivePreview => _sosVideoRequest != null || IsLocalMvPreview || IsHomeMvPreview;
    internal bool IsSosVideoMode => _sosVideoRequest != null && _soloLive == null;
    internal string ActiveLiveKey => _homeMvSource?.Key ?? _localMvPath ?? (_sosVideoRequest == null ? null : _soloLive?.key ?? PrismLiveCatalog.SosKey);
    internal double LiveDuration => _homeMv?.Duration ?? _localMv?.Duration ?? _soloLive?.Duration ?? PrismSosOpeningMotion.PreviewEndTime;
    internal double LiveAudioDuration => _localMv?.AudioDuration ?? _liveAudio?.Duration ?? 0d;
    internal double LiveAudibleTime => _localMv?.AudibleTime ?? _liveAudio?.AudibleTime ?? -1d;
    internal PrismStageVideoCatalog.Clip[] SoloScreenClips => _soloLive == null ? null : CurrentStageVideo?.clips;
    internal bool UsesAuthoredSosView => IsSosVideoMode && IsViewingSosStage && ActiveOriginalStageCamera != null;
    internal string SosVideoStatus { get; private set; }
    internal double SosVideoSeconds => _homeMv != null ? _homeMv.Time : _localMv?.Ready == true ? _localMv.Time :
        _sosSequence != null && AnimationPlayer.Instance != null &&
        AnimationPlayer.Instance.TryReadBoundedPreview(_sosVideoOwner, out var time) ? time : -1d;
    internal long SosVideoDisplayedFrame => _sosVideo?.DisplayedFrame ?? -1;
    internal int SosCameraIndex => _sosSequence?.Index ?? -1;
    internal int SosCameraCount => _sosSequence?.Count ?? 0;
    internal bool SosTimelineReady => (_homeMv != null || _localMv?.Ready == true || _sosVideo != null || _soloScreens != null) && SosVideoSeconds >= 0d;
    internal bool SosTimelinePaused => _homeMv?.Paused ?? _localMv?.Paused ?? _sosPaused;
    internal bool SosTimelineResumeRequested => _sosResumeRequested;
    internal bool SosTimelineVideoPending => _sosPaused && !_sosVideoSynchronized;
    internal PrismMvCameraSettings MvCameraSettings { get; set; }
    internal PrismMvRecorder MvRecorder { get; private set; }
    internal AudioClip MvRecordingAudio => _localMv?.Audio ?? _liveAudio?.Clip;
    internal bool CanRecordMv => SosTimelineReady && !_exportingLive &&
        SosVideoSeconds < LiveDuration && (HomeMvCamera != null || LocalMvCamera != null || ActiveOriginalStageCamera != null);

    internal void StartMvRecording(string folder)
    {
        if (MvRecorder == null) MvRecorder = gameObject.AddComponent<PrismMvRecorder>();
        MvRecorder.Begin(this, folder);
    }

    internal bool PauseForMvRecording()
    {
        if (_homeMv != null) { _homeMv.Pause(); return true; }
        if (_localMv != null) { _localMv.Pause(); return true; }
        _sosResumeRequested = false;
        return PauseSosTimeline(AnimationPlayer.Instance);
    }

    internal bool MvRecordingPosePending =>
        _homeMv == null && _localMv == null && AnimationPlayer.Instance.IsBoundedSeekPending(_sosVideoOwner);

    internal bool PrepareMvRecordingFrame(double seconds)
    {
        if (_homeMv != null || _localMv != null) return true;
        // The paused preview must validate its own displayed frame again
        // when the recorder releases the timeline.
        _sosVideoSynchronized = false;
        var ready = _sosVideo?.ApplyPaused(seconds, scrubbing: true) ?? _soloScreens.ApplyExternal(seconds, true);
        if (LiveScreenError is { } error) throw new InvalidOperationException(error);
        if (ready && _sosVideo != null)
            _sosStageScreen.Apply(seconds, _sosVideo.ActiveSurface != PrismSosStageVideo.Surface.None);
        return ready;
    }

    internal void SampleMvRecordingFrame(double seconds)
    {
        if (_homeMv != null)
            _homeMv.Seek(seconds, false);
        else if (_localMv != null)
            _localMv.Seek(seconds, false);
        else if (!AnimationPlayer.Instance.QueueBoundedPreviewSeek(_sosVideoOwner, seconds, seconds, null))
            throw new InvalidOperationException("无法定位 MV 录制帧");
    }
    internal double SosCutStart(int index) => _sosSequence.CutStart(index);
    internal bool CanExportCatalogMv => !_exportingLive && MvRecorder?.ControlsPlayback != true && !IsLocalMvPreview && SosTimelineReady &&
        CurrentScene != null && CurrentModel != null && ActiveOriginalStageCamera != null;

    internal PrismMvExport BeginCatalogMvExport(bool includeAnimation)
    {
        if (!CanExportCatalogMv) throw new InvalidOperationException("请先打开并载入目录中的 MV");
        var time = SosVideoSeconds;
        var resume = !_sosPaused || _sosResumeRequested;
        var owner = _sosVideoOwner;
        var export = new PrismMvExport(ActiveLiveKey, CurrentScene, CurrentModel,
            ActiveOriginalStageCamera, _sosSequence.ForkForExport(), _sosStageScreen,
            _soloLive == null ? null : CurrentStageVideo, _liveAudio.Clip,
            LiveDuration, includeAnimation, MvCameraSettings, () =>
            {
                _exportingLive = false;
                if (_sosVideoOwner == owner) SeekSosTimeline(time, false, resume);
            });
        if (!PauseSosTimeline(AnimationPlayer.Instance)) throw new InvalidOperationException("无法暂停 MV 以导出");
        _exportingLive = true;
        RestoreLivePerformer();
        return export;
    }

    internal bool SeekSosTimeline(double seconds, bool scrubbing, bool resumeAfterSeek = false)
    {
        if (!SosTimelineReady || !double.IsFinite(seconds) || MvRecorder?.ControlsPlayback == true) return false;
        var duration = LiveDuration;
        var end = seconds >= duration;
        seconds = Math.Round(Math.Clamp(seconds, 0d, duration) * PrismSosOpeningMotion.FrameRate) /
            PrismSosOpeningMotion.FrameRate;
        if (_homeMv != null)
        {
            try { _homeMv.Seek(end ? duration : Math.Min(seconds, duration), !scrubbing && resumeAfterSeek); return true; }
            catch (Exception ex) { FailHomeMv(ex); return false; }
        }
        if (_localMv != null)
        {
            try { _localMv.Seek(end ? duration : Math.Min(seconds, duration), !scrubbing && resumeAfterSeek); return true; }
            catch (Exception ex) { FailLocalMv(ex); return false; }
        }
        var player = AnimationPlayer.Instance;
        if (!PauseSosTimeline(player)) return false;
        var sequence = _sosSequence;
        var cut = sequence.FindCut(seconds);
        if (!player.QueueBoundedPreviewSeek(_sosVideoOwner, seconds, sequence.CutStart(cut),
            () => sequence.CaptureSeekAnchor(cut))) return false;
        _sosResumeRequested = !scrubbing && resumeAfterSeek && seconds < duration;
        _sosScrubbing = scrubbing;
        return true;
    }

    internal void ToggleSosTimelinePause()
    {
        if (!SosTimelineReady || MvRecorder?.ControlsPlayback == true) return;
        if (_homeMv != null)
        {
            try { if (_homeMv.Paused) _homeMv.Play(); else _homeMv.Pause(); }
            catch (Exception ex) { FailHomeMv(ex); }
            return;
        }
        if (_localMv != null)
        {
            try
            {
                if (_localMv.Paused) _localMv.Play();
                else _localMv.Pause();
            }
            catch (Exception ex) { FailLocalMv(ex); }
            return;
        }
        if (!_sosPaused)
        {
            PauseSosTimeline(AnimationPlayer.Instance);
            return;
        }
        if (_sosScrubbing) return;
        if (_sosResumeRequested) { _sosResumeRequested = false; return; }
        if (SosVideoSeconds >= LiveDuration && !SeekSosTimeline(0d, false)) return;
        _sosResumeRequested = true;
    }

    bool PauseSosTimeline(AnimationPlayer player)
    {
        if (!player.SetBoundedPreviewPaused(_sosVideoOwner, true)) return false;
        if (!_sosPaused)
        {
            _liveAudio.Pause();
            _sosVideo?.Pause();
        }
        _sosPaused = true;
        _sosVideoSynchronized = false;
        return true;
    }

    internal void ToggleSosStageVideo() => ToggleLivePreview(null);

    internal bool CanPlayLive(PrismLiveCatalog.Row row) => (row.IsSos || row.IsSolo) && CanUseLivePerformer;

    internal bool CanUseLivePerformer => CanUseSosStageCamera && CurrentModel != null &&
        CurrentFacialController?.IsReady == true && PrismSdPreview.RenderRoot == null &&
        AnimationPlayer.Instance != null;

    internal void ToggleLivePreview(PrismLiveCatalog.Row row)
    {
        if (IsLivePreview)
        {
            if (IsSceneLoadPending) ClearScene();
            else StopSosStageVideo();
            return;
        }
        if (!CanPlayLive(row ?? PrismLiveCatalog.Sos) || IsSceneLoadPending) return;
        var solo = row?.IsSolo == true ? row : null;
        if (solo != null && (CurrentSceneBundleName != solo.bundle || _originalStageCamera == null))
            ClearScene();
        ExitOriginalStageCamera();
        _soloLive = solo;
        SosVideoStatus = "正在读取舞台、台屏和歌曲音轨…";
        _sosVideoRequest = StartCoroutine(PlayLivePreview(CurrentModel, solo));
    }

    IEnumerator PlayLivePreview(GameObject model, PrismLiveCatalog.Row solo)
    {
        yield return null;
        var bundle = solo?.bundle ?? PrismMvStageCamera.SosBundle;
        if (CurrentSceneBundleName != bundle || IsSceneModelPreview)
        {
            var record = Array.Find(PrismAssembledStage.Catalog, item => item.Bundle == bundle);
            if (record?.Available != true) { FailSosStageVideo("原版舞台资源未通过校验"); yield break; }
            LoadAssembledScene(record);
            while (IsSceneLoadPending) yield return null;
        }
        if (!CanUseLivePerformer || CurrentModel != model || !model.activeInHierarchy ||
            CurrentSceneBundleName != bundle || _originalStageCamera?.OpeningAtWorldOrigin != true ||
            (solo == null ? _sosStageScreen == null : CurrentStageVideo?.Available != true))
        { FailSosStageVideo("角色、原版舞台或台屏绑定未能载入"); yield break; }

        _liveMedia = new PrismStageMedia(solo == null ? null : CurrentStageVideo, text => SosVideoStatus = text);
        yield return _liveMedia.Run();
        var preparationError = _liveMedia.Error;
        _liveMedia.Dispose();
        _liveMedia = null;
        if (preparationError != null) { FailSosStageVideo(preparationError.Message); yield break; }
        if (CurrentModel != model || CurrentSceneBundleName != bundle || IsSceneLoadPending)
        { FailSosStageVideo("准备期间角色或舞台已切换"); yield break; }
        SosVideoStatus = "正在载入台屏和歌曲音轨…";
        try
        {
            var manager = BundleManager.Instance;
            var live = solo ?? PrismLiveCatalog.Sos;
            _liveAudio = new PrismLiveAudioSession(live.audio, manager.EffectiveBundleRoot, manager.InstalledBundleRoot);
            if (solo == null)
            {
                _sosVideo = _sosStageScreen.OpenVideo();
                _sosVideo.Prepare();
            }
            else _soloScreens = new PrismStageVideoSession(_sceneInstance, CurrentStageVideo);
        }
        catch (Exception ex) { FailSosStageVideo(ex.Message); yield break; }
        var prepareUntil = Time.realtimeSinceStartupAsDouble + 20d;
        var ready = false;
        while (CurrentModel == model && LiveScreenError == null && Time.realtimeSinceStartupAsDouble < prepareUntil)
        {
            try
            {
                var audioReady = _liveAudio.Prepare(transform);
                var screensReady = _sosVideo?.Ready ?? _soloScreens.ApplyExternal(0d, true);
                ready = audioReady && screensReady;
            }
            catch (Exception ex) { FailSosStageVideo(ex.Message); yield break; }
            if (ready) break;
            yield return null;
        }
        if (CurrentModel != model) { _sosVideoRequest = null; StopSosStageVideo(); yield break; }
        if (LiveScreenError != null || !ready) { FailSosStageVideo(LiveScreenError ?? "解码器准备超时"); yield break; }

        var player = AnimationPlayer.Instance;
        var audio = _liveAudio;
        double ReadAudioTime() => audio.Time;
        _sosVideoOwner = solo == null ? player.PlaySosStageVideoAsync(ReadAudioTime) : player.PlaySoloLiveAsync(solo, ReadAudioTime);
        while (player.IsBoundedPreviewPending(_sosVideoOwner)) yield return null;
        if (!player.TryReadBoundedPreview(_sosVideoOwner, out var time))
        { FailSosStageVideo(player.LastPlaybackError ?? "Live 角色动作未能启动"); yield break; }

        PrismSosOpeningMotion.Sequence sequence;
        try
        {
            var manager = BundleManager.Instance;
            var animator = model.GetComponent<Animator>();
            sequence = solo == null
                ? new PrismSosOpeningMotion.Sequence(manager.EffectiveBundleRoot, manager.gameInstallRoot, animator)
                : new PrismSosOpeningMotion.Sequence(manager.EffectiveBundleRoot, manager.gameInstallRoot, animator, solo);
            if (solo == null)
                _sosGaze = PrismSosGaze.Bind(CurrentHead, model.transform, _originalStageCamera);
        }
        catch (Exception ex) { FailSosStageVideo(ex.Message); yield break; }

        using (var tracking = new PrismCoroutineBatch(new[] { sequence.PrepareFollowSamples(player, _sosVideoOwner) }, concurrency: 1))
        {
            yield return tracking.Run();
            if (tracking.Error != null)
            { FailSosStageVideo(tracking.Error.Message); yield break; }
        }
        audio.Play(time);
        _sosVideo?.Play(time);
        ActiveOriginalStageCamera = _originalStageCamera;
        _sosSequence = sequence;
        var lastSurface = PrismSosStageVideo.Surface.None;
        Debug.Log($"[LivePreview] MV start · key={ActiveLiveKey} · scene={CurrentSceneBundleName} · cameras={SosCameraCount}");
        while (!IsSceneLoadPending && player.TryReadBoundedPreview(_sosVideoOwner, out time) &&
               CanUseLivePerformer)
        {
            if (_exportingLive || MvRecorder?.IsRecordingFrames == true) { yield return null; continue; }
            if (player.IsBoundedSeekPending(_sosVideoOwner)) { yield return null; continue; }
            var frameTime = time;
            if (_sosPaused)
            {
                if (!_sosVideoSynchronized)
                {
                    try { _sosVideoSynchronized = _sosVideo?.ApplyPaused(time, _sosScrubbing) ?? _soloScreens.ApplyExternal(time, true); }
                    catch (Exception ex) { FailSosStageVideo(ex.Message); yield break; }
                }
                if (_sosResumeRequested && _sosVideoSynchronized &&
                    player.SetBoundedPreviewPaused(_sosVideoOwner, false))
                {
                    _sosResumeRequested = _sosPaused = false;
                    _liveAudio.Play(time);
                    _sosVideo?.Play(time);
                }
            }
            else
            {
                frameTime = Math.Min(LiveDuration, audio.Time);
                try
                {
                    if (_sosVideo != null) _sosVideo.Apply(frameTime);
                    else _soloScreens.ApplyExternal(frameTime, false);
                }
                catch (Exception ex) { FailSosStageVideo(ex.Message); yield break; }
            }
            if (LiveScreenError != null) { FailSosStageVideo(LiveScreenError); yield break; }
            if (_sosVideo != null)
            {
                _sosStageScreen.Apply(frameTime, _sosVideo.ActiveSurface != PrismSosStageVideo.Surface.None);
                if (_sosVideo.ActiveSurface != lastSurface)
                {
                    lastSurface = _sosVideo.ActiveSurface;
                    Debug.Log($"[SosStageVideo] Screen change · time={frameTime:F3}s · surface={lastSurface} · decodedFrame={SosVideoDisplayedFrame}");
                }
            }
            if (!_sosPaused && time >= LiveDuration)
            {
                // Render the last authored camera once. Then return to standby
                // instead of freezing the movie on an unimplemented live feed.
                yield return null;
                _sosVideoRequest = null;
                StopSosStageVideo();
                SosVideoStatus = "播放结束，已恢复待机画面";
                Debug.Log($"[LivePreview] MV end · time={time:F3}s · standby restored");
                yield break;
            }
            yield return null;
        }
        _sosVideoRequest = null;
        StopSosStageVideo();
    }

    string LiveScreenError => _sosVideo?.Error ?? _soloScreens?.Failure;
    internal int SoloLiveVisibleScreens => _soloScreens?.VisibleScreens ?? 0;

    internal string DescribeSosVideo()
    {
        var time = SosVideoSeconds;
        if (!SosTimelineReady) return SosVideoStatus ?? "正在准备播放…";
        if (_homeMv != null)
            return $"{time:F1} / {LiveDuration:F1} 秒 · {_homeMv.Source.Label}\n{_homeMv.Source.Cast}";
        if (_localMv != null)
            return $"{time:F1} / {LiveDuration:F1} 秒 · {LocalMvPerformerCount} 个演出位\n{Path.GetFileNameWithoutExtension(_localMvPath)}";
        var camera = ActiveOriginalStageCamera != null ? $"镜头 {Math.Max(1, SosCameraIndex + 1)}/{SosCameraCount}" : "自由视角";
        var screen = _soloLive != null ? (string.IsNullOrEmpty(_soloScreens.CurrentTitle) ? "当前无文件台屏" : _soloScreens.CurrentTitle) :
            time >= PrismSosStageVideo.EndTime ? "文件视频已结束，尾段实时回显未接入" :
            time < PrismSosStageVideo.FirstVideoTime ? $"原版开场灯效 · {PrismSosStageVideo.FirstVideoTime - time:F1} 秒后播放视频" :
            _sosVideo.ActiveSurface == PrismSosStageVideo.Surface.None ? "原版非视频时段" : "台屏视频播放中";
        if (_sosScrubbing) screen = "正在拖动";
        else if (SosTimelineVideoPending) screen = "正在定位台屏帧…";
        else if (_sosPaused) screen = "已暂停 · " + screen;
        return $"{time:F1} / {LiveDuration:F1} 秒 · {camera}\n{screen}";
    }

    void FailSosStageVideo(string reason)
    {
        var label = _soloLive?.Label ?? "《SOS》";
        _sosVideoRequest = null;
        StopSosStageVideo();
        SosVideoStatus = label + " 未能播放：" + reason;
        Debug.LogWarning("[LivePreview] " + SosVideoStatus);
    }

    void StopSosStageVideo()
    {
        MvRecorder?.Stop();
        StopLocalMv();
        StopHomeMv();
        _sosPaused = _sosScrubbing = _sosResumeRequested = _sosVideoSynchronized = false;
        if (_sosVideoRequest != null) StopCoroutine(_sosVideoRequest);
        _sosVideoRequest = null;
        _liveMedia?.Dispose();
        _liveMedia = null;
        RestoreLivePerformer();
        _sosGaze?.Restore();
        _sosGaze = null;
        if (_sosSequence != null)
        {
            _sosSequence = null;
            if (ActiveOriginalStageCamera != null) ExitOriginalStageCamera();
        }
        if (_sosVideo != null)
        {
            _sosVideo.Dispose();
            _sosVideo = null;
            _sosStageScreen?.Apply(null);
        }
        _soloScreens?.Dispose();
        _soloScreens = null;
        _liveAudio?.Dispose();
        _liveAudio = null;
        _soloLive = null;
        if (_sosVideoOwner != -1) AnimationPlayer.Instance?.EndBoundedPreview(_sosVideoOwner);
        _sosVideoOwner = -1;
        SosVideoStatus = null;
    }

    internal void ApplyLivePerformerVisibility(GameObject model, double time)
    {
        if (_exportingLive || model == null || model != CurrentModel || _sosSequence == null) return;
        if (_sosSequence.PerformerVisible(time))
        {
            RestoreLivePerformer();
        }
        else if (model.activeSelf)
        {
            _liveHiddenPerformer = model;
            model.SetActive(false);
        }
    }

    void RestoreLivePerformer()
    {
        if (_liveHiddenPerformer != null) _liveHiddenPerformer.SetActive(true);
        _liveHiddenPerformer = null;
    }

    internal PrismSosOpeningMotion.Sample? UpdateSosSequenceSample()
    {
        if (_exportingLive || _sosSequence == null) return null;
        var time = SosVideoSeconds;
        if (time < 0) return null;
        try
        {
            var shot = _sosSequence.Evaluate(time);
            if (_sosGaze != null && AnimationPlayer.Instance.SosExpressions is { } expressions)
                _sosGaze.Apply(expressions.EvaluateGaze(time), shot.Position);
            return shot;
        }
        catch (Exception ex) { FailSosStageVideo(ex.Message); return null; }
    }
}
