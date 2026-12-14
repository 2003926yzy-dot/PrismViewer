using System;
using System.Collections;
using UnityEngine;

public sealed partial class CharacterLoader
{
    PrismStageVideoSession _stageVideo;
    Coroutine _stageVideoRoutine;
    internal PrismStageVideoCatalog.Stage CurrentStageVideo => PrismStageVideoCatalog.Find(CurrentSceneBundleName);
    internal bool IsStageVideoPlaying => _stageVideo != null;
    internal double StageVideoSeconds => _stageVideo?.TimeSeconds ?? -1;
    internal int StageVideoVisibleScreens => _stageVideo?.VisibleScreens ?? 0;
    internal string StageVideoStatus { get; private set; }

    internal void ToggleStageVideo()
    {
        if (IsStageVideoPlaying) { StopStageVideo(); return; }
        var source = CurrentStageVideo;
        if (_sceneInstance == null || IsSceneLoadPending || source?.Available != true) return;
        try
        {
            _stageVideo = new PrismStageVideoSession(_sceneInstance, source);
            StageVideoStatus = "正在准备原版台屏视频…";
            _stageVideoRoutine = StartCoroutine(TickStageVideo());
        }
        catch (Exception error) { ReportStageVideoError(error.Message); }
    }

    IEnumerator TickStageVideo()
    {
        yield return null;
        while (_stageVideo != null && !IsSceneLoadPending)
        {
            string error = null;
            try { _stageVideo.Tick(); }
            catch (Exception ex) { error = ex.Message; }
            error ??= _stageVideo.Failure;
            if (error != null)
            {
                _stageVideoRoutine = null;
                ReportStageVideoError(error);
                yield break;
            }
            if (_stageVideo.IsFinished)
            {
                _stageVideoRoutine = null;
                StopStageVideo();
                StageVideoStatus = "台屏时间轴已结束，已恢复预览前的舞台状态";
                yield break;
            }
            var seconds = _stageVideo.TimeSeconds;
            var title = _stageVideo.CurrentTitle;
            StageVideoStatus = seconds == 0 && title == null ? "正在准备原版台屏视频…" :
                title == null ? $"原台屏 · {seconds:F1} 秒（此时没有文件视频片段）" :
                $"原台屏 · {seconds:F1} 秒 · {title}（独立舞台时间轴）";
            yield return null;
        }
        _stageVideoRoutine = null;
        StopStageVideo();
    }

    void ReportStageVideoError(string error)
    {
        StopStageVideo();
        StageVideoStatus = "台屏视频未能播放：" + error;
        Debug.LogWarning("[StageVideo] " + StageVideoStatus);
    }

    void StopStageVideo()
    {
        if (_stageVideoRoutine != null) StopCoroutine(_stageVideoRoutine);
        _stageVideoRoutine = null;
        _stageVideo?.Dispose();
        _stageVideo = null;
        StageVideoStatus = null;
    }
}
