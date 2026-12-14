using System;
using System.Collections;
using UnityEngine;

public sealed partial class CharacterLoader
{
    Coroutine _sosOpeningRequest;
    PrismSosOpeningMotion _sosMotion;
    PrismSosStageScreen _sosStageScreen;
    int _sosAnimationOwner = -1;
    internal bool CanUseSosOpening => CanUseLivePerformer;
    internal bool IsSosOpeningActive => _sosMotion != null;
    internal bool IsSosOpeningPending => _sosOpeningRequest != null;
    internal string SosOpeningStatus { get; private set; }
    internal double SosOpeningSeconds => AnimationPlayer.Instance != null &&
        AnimationPlayer.Instance.TryReadBoundedPreview(_sosAnimationOwner, out var time) ? time : -1d;

    internal void ToggleSosOpening()
    {
        if (IsSosOpeningActive || IsSosOpeningPending)
        {
            ExitOriginalStageCamera();
            return;
        }
        if (!CanUseSosOpening || IsSceneLoadPending) return;
        StopSosStageVideo();
        ExitOriginalStageCamera();
        SosOpeningStatus = "正在读取《SOS》原版开场运镜…";
        _sosOpeningRequest = StartCoroutine(PrepareSosOpening(CurrentModel));
    }

    IEnumerator PrepareSosOpening(GameObject model)
    {
        yield return null;
        var manager = BundleManager.Instance;
        var player = AnimationPlayer.Instance;
        PrismSosOpeningMotion motion = null;
        try { motion = PrismSosOpeningMotion.Read(manager.EffectiveBundleRoot, manager.gameInstallRoot); }
        catch (Exception ex)
        {
            FailSosOpening(ex.Message);
            yield break;
        }
        if (CurrentSceneBundleName != PrismMvStageCamera.SosBundle)
        {
            var record = Array.Find(PrismAssembledStage.Catalog, item => item.Bundle == PrismMvStageCamera.SosBundle);
            if (record?.Available != true)
            {
                FailSosOpening("原版舞台资源未通过校验");
                yield break;
            }
            LoadAssembledScene(record);
            while (IsSceneLoadPending) yield return null;
        }
        if (model == null || CurrentModel != model || !CanUseSosOpening ||
            CurrentSceneBundleName != PrismMvStageCamera.SosBundle || _originalStageCamera?.OpeningAtWorldOrigin != true ||
            _sosStageScreen == null)
        {
            FailSosOpening("当前角色或原场景站位不可用");
            yield break;
        }
        _sosAnimationOwner = player.PlaySosOpeningAsync();
        SosOpeningStatus = "正在加载《SOS》角色动作…";
        while (player.IsBoundedPreviewPending(_sosAnimationOwner)) yield return null;
        if (CurrentModel != model || !player.TryReadBoundedPreview(_sosAnimationOwner, out var time))
        {
            FailSosOpening(player.LastPlaybackError ?? "《SOS》角色动作未能启动");
            yield break;
        }
        _sosOpeningRequest = null;
        _sosMotion = motion;
        _sosStageScreen.Apply(time);
        ActiveOriginalStageCamera = _originalStageCamera;
    }

    void FailSosOpening(string reason)
    {
        _sosOpeningRequest = null;
        EndSosOpening();
        SosOpeningStatus = "《SOS》开场运镜未启动：" + reason;
        Debug.LogWarning("[SosOpening] " + SosOpeningStatus);
    }

    void EndSosOpening()
    {
        if (!IsSosOpeningActive && !IsSosOpeningPending && _sosAnimationOwner == -1) return;
        if (_sosOpeningRequest != null) StopCoroutine(_sosOpeningRequest);
        _sosOpeningRequest = null;
        _sosMotion = null;
        _sosStageScreen?.Apply(null);
        if (_sosAnimationOwner != -1) AnimationPlayer.Instance?.EndBoundedPreview(_sosAnimationOwner);
        _sosAnimationOwner = -1;
        SosOpeningStatus = null;
    }

    internal PrismSosOpeningMotion.Sample? UpdateSosOpeningSample()
    {
        if (_sosMotion == null) return null;
        var player = AnimationPlayer.Instance;
        if (player == null || !CanUseSosOpening || !player.TryReadBoundedPreview(_sosAnimationOwner, out var time) ||
            time < 0 || time > PrismSosOpeningMotion.LastTime)
        {
            ExitOriginalStageCamera();
            return null;
        }
        SosOpeningStatus = time == PrismSosOpeningMotion.LastTime
            ? "《SOS》开场已结束；第 280 帧起的人物跟拍尚未接入"
            : "《SOS》正在播放开场运镜（0–279 帧）";
        _sosStageScreen.Apply(time);
        return _sosMotion.Evaluate(time);
    }
}
