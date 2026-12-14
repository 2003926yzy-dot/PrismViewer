using System.Collections.Generic;
using UnityEngine;

public sealed partial class AnimationPlayer
{
    AnimationClip _standaloneLipClip;
    GameObject _standaloneLipModel;
    float _standaloneLipTime;
    public AnimationClip CurrentLipClip => _standaloneLipClip;
    public string LastPlaybackError { get; private set; }

    void PlayStandaloneLip(AnimationClip clip)
    {
        StopStandaloneLip();
        ClearFaceCompanion(); ClearLiveFaceLayer();
        _standaloneLipClip = clip;
        _standaloneLipModel = CharacterLoader.Instance != null ? CharacterLoader.Instance.CurrentModel : null;
        _standaloneLipTime = 0f;
        FindFacialController()?.BeginMouthDrivenExpression();
        ApplyStandaloneLip(advanceTime: false);
        Debug.Log($"[AnimPlayer] Lip-only '{clip.name}' length={clip.length:F3}s target=isolated-LayerWeightReciever bodyGraphUntouched=True");
    }

    void ApplyStandaloneLip(bool advanceTime = true)
    {
        if (_standaloneLipClip == null) return;
        if (CharacterLoader.Instance == null || _standaloneLipModel != CharacterLoader.Instance.CurrentModel)
        { StopStandaloneLip(); return; }
        if (advanceTime) _standaloneLipTime += Mathf.Max(0f, Time.unscaledDeltaTime);
        if (_standaloneLipClip.length > 0f) _standaloneLipTime %= _standaloneLipClip.length;
        var values = PrismLipClipSampler.Sample(_standaloneLipClip, _standaloneLipTime);
        var facial = FindFacialController();
        if (facial == null) return;
        if (!facial.IsMouthDriven) facial.BeginMouthDrivenExpression();
        facial.ApplyDrivenLip(values.a, values.i, values.u, values.e, values.o);
    }

    void StopStandaloneLip()
    {
        if (_standaloneLipClip == null) return;
        _standaloneLipClip = null; _standaloneLipModel = null; _standaloneLipTime = 0f;
        FindFacialController()?.EndMouthDrivenExpression();
    }

    static Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> CaptureGenericPreviewRest(GameObject model)
    {
        var result = new Dictionary<Transform, (Vector3, Quaternion, Vector3)>();
        foreach (var transform in model.GetComponentsInChildren<Transform>(true))
            result[transform] = (transform.localPosition, transform.localRotation, transform.localScale);
        return result;
    }

    static void RestoreGenericPreviewRest(Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> pose)
    {
        if (pose == null) return;
        foreach (var pair in pose)
        {
            if (pair.Key == null) continue;
            pair.Key.localPosition = pair.Value.position;
            pair.Key.localRotation = pair.Value.rotation;
            pair.Key.localScale = pair.Value.scale;
        }
    }
}
