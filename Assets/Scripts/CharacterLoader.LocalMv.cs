using System;
using System.Collections;
using System.IO;
using UnityEngine;

public sealed partial class CharacterLoader
{
    AssetBundleCreateRequest _localMvLoad;
    Coroutine _localMvTick;
    PrismLocalMvSession _localMv;
    string _localMvPath;

    internal bool IsLocalMvPreview => _localMvPath != null;
    internal bool CanOpenLocalMv => !IsLivePreview && _localMvLoad == null && !IsSceneLoadPending && PrismSdPreview.RenderRoot == null;
    internal int LocalMvPerformerCount => _localMv?.PerformerCount ?? 0;
    internal Camera LocalMvCamera => _localMv?.Ready == true ? _localMv.Camera : null;

    internal void OpenLocalMv(string path)
    {
        if (!CanOpenLocalMv) return;
        try
        {
            path = Path.GetFullPath(path.Trim().Trim('"'));
            if (!File.Exists(path)) throw new FileNotFoundException("未找到本地演出包");
            ClearScene();
            AnimationPlayer.Instance?.Stop();
            _localMvLoad = AssetBundle.LoadFromFileAsync(path);
            _localMvPath = path;
            SosVideoStatus = "正在载入本地多人 MV…";
            _localMvLoad.completed += operation => FinishLocalMvLoad((AssetBundleCreateRequest)operation);
        }
        catch (Exception ex) { FailLocalMv(ex); }
    }

    void FinishLocalMvLoad(AssetBundleCreateRequest request)
    {
        var bundle = request.assetBundle;
        _localMvLoad = null;
        if (this == null || _localMvPath == null)
        {
            if (bundle != null) bundle.Unload(true);
            return;
        }
        try
        {
            if (bundle == null) throw new InvalidDataException("无法打开 Windows Unity 演出包");
            _localMv = new PrismLocalMvSession(bundle);
            _localMvTick = StartCoroutine(RunLocalMv(CurrentModel));
        }
        catch (Exception ex)
        {
            if (_localMv == null && bundle != null) bundle.Unload(true);
            FailLocalMv(ex);
        }
    }

    IEnumerator RunLocalMv(GameObject selectedModel)
    {
        // Defer one frame so this coroutine has an owner before failure or cancellation.
        yield return null;
        var deadline = Time.realtimeSinceStartupAsDouble + 20d;
        while (CurrentModel == selectedModel)
        {
            try
            {
                if (!_localMv.Ready)
                {
                    if (_localMv.Prepare())
                    {
                        if (selectedModel != null && selectedModel.activeSelf)
                        {
                            _liveHiddenPerformer = selectedModel;
                            selectedModel.SetActive(false);
                        }
                        _localMv.Play();
                        SosVideoStatus = null;
                    }
                    else if (Time.realtimeSinceStartupAsDouble >= deadline)
                        throw new InvalidDataException("演出音轨准备超时");
                }
                else _localMv.Tick();
            }
            catch (Exception ex)
            {
                _localMvTick = null;
                FailLocalMv(ex);
                yield break;
            }
            yield return null;
        }
        _localMvTick = null;
        StopSosStageVideo();
    }

    void FailLocalMv(Exception error)
    {
        StopSosStageVideo();
        SosVideoStatus = "本地 MV 无法播放 · " + error.Message;
        Debug.LogWarning("[LocalMV] " + error.Message);
    }

    void StopLocalMv()
    {
        if (!IsLocalMvPreview) return;
        if (_localMvTick != null) StopCoroutine(_localMvTick);
        _localMvTick = null;
        _localMvPath = null;
        var session = _localMv;
        _localMv = null;
        session?.Dispose();
        Camera.main?.GetComponent<OrbitCamera>()?.ReleaseOriginalStageCamera();
    }

    void OnDestroy()
    {
        StopStageVideo();
        StopSosStageVideo();
    }
}
