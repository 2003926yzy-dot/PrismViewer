using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Runtime counterpart of the game's ExpressionAndIkController/FaceAnimParam.
/// It writes the original FaceAnimation Animator parameters and keeps gaze as
/// an independent EyeBall material channel.
/// </summary>
[DefaultExecutionOrder(9250)]
public sealed class PrismFacialController : MonoBehaviour
{
    public static readonly string[] StandardParameters =
    {
        "Mouth_A", "Mouth_I", "Mouth_U", "Mouth_E", "Mouth_O",
        "Mouth_SA", "Mouth_SI", "Mouth_SE",
        "MouthSerious", "MouthShy", "MouthSurprise", "MouthAnger",
        "EyeLClose", "EyeRClose", "EyeLSmile", "EyeRSmile",
        "EyeBrowSerious", "EyeBrowSad", "EyeBrowUnique",
        "EyeBrowUp", "EyeBrowDown"
    };

    static readonly string[] MouthParameters =
    {
        "Mouth_A", "Mouth_I", "Mouth_U", "Mouth_E", "Mouth_O",
        "Mouth_SA", "Mouth_SI", "Mouth_SE",
        "MouthSerious", "MouthShy", "MouthSurprise", "MouthAnger"
    };

    static readonly string[] BrowParameters =
    {
        "EyeBrowSerious", "EyeBrowSad", "EyeBrowUnique", "EyeBrowUp", "EyeBrowDown"
    };

    sealed class EyeMaterial
    {
        public Material material;
        public Vector4 restIrisUv;
    }

    readonly Dictionary<string, float> _values =
        new(StringComparer.Ordinal);
    readonly HashSet<int> _availableHashes = new();
    readonly List<EyeMaterial> _eyeMaterials = new();
    // The twelve original FaceMouth.Mouth direct-blend clips bind only these
    // blendshape attributes (CRC32 of the raw mesh channel name). Shared face
    // topology includes the eye-hole meshes, but not their eyelid channels.
    // Slots follow MouthParameters/FaceMouth's ordered children; 0 denotes no
    // binding on a part for that child. Preserve any blend driven by a live child.
    static readonly uint[] SharedFaceMouthChannels =
    {
        3988187696, 3815596546, 4151066189, 3940232745, 168740663, 2367252510,
        2210586668, 2322902023, 316010537, 4033030390, 555959128, 3120076523
    };
    static readonly Dictionary<string, uint[]> MouthChannels = new(StringComparer.Ordinal)
    {
        ["face"] = SharedFaceMouthChannels, ["face_close"] = SharedFaceMouthChannels,
        ["eye_hole_L"] = SharedFaceMouthChannels, ["eye_hole_R"] = SharedFaceMouthChannels,
        ["mouth_hole"] = SharedFaceMouthChannels, ["mouth_inner"] = SharedFaceMouthChannels,
        ["faceline"] = new uint[] { 3234746910, 3457538604, 3658778211, 3349386759, 662077209, 0, 0, 0, 0, 0, 179724255, 0 },
        ["teeth"] = new uint[] { 3031904427, 3127687321, 2926437590, 3017471154, 1393499564, 3936166664, 3829836602, 3991987985, 0, 1936040517, 1942530020, 2071823016 },
        ["mouthline"] = new uint[] { 3751679162, 3511000200, 3309617351, 3639857315, 942029245, 2152082142, 2392695532, 2267803335, 534614194, 919051485, 2371428012, 59038387 },
        ["tongue"] = new uint[] { 2006332309, 2035137447, 1833756648, 1895561100, 2418941586, 725557152, 635738002, 743627705, 2524196463, 2962210063, 3842172277, 4242795320 }
    };
    readonly List<(SkinnedMeshRenderer renderer, int channel, int owner, float rest)> _mouthRest = new();

    GameObject _headRoot;
    Animator _faceAnimator;
    float _nextBlinkTime;
    float _blinkStartTime = -1f;
    List<float> _timelineBlinks;
    float _timelineBlinkTime;
    const float BlinkDuration = .24f;
    const float BlinkTravelTime = .10f;
    const float FirstBlinkMin = 1.5f, FirstBlinkMax = 3.5f;
    const float BlinkRestMin = 2.4f, BlinkRestMax = 5.2f;
    float _gazeX;
    float _gazeY;
    bool _gazeDirty;
    // Ownership layers (can stack for Live: mouth from LipSync, blink/eyes free):
    // - clip: *_Exp/*_facial SampleAnimation owns bones; pause FaceAnimation.
    // - mouth: LipSyncTable owns A/I/U/E/O; auto-blink / eye / brow still live.
    // - full: ExpressionEvent / FaceAnimParam owns eye/brow/custom (and may mute blink).
    bool _clipOwned;
    bool _mouthOwned;
    bool _fullParamOwned;
    bool _pauseFaceAnimator;
    bool _savedAutoBlink = true;
    bool _savedFaceAnimatorEnabled = true;

    public bool AutoBlink { get; set; } = true;
    public bool IsClipDriven => _clipOwned;
    public bool IsMouthDriven => _mouthOwned;
    public bool IsFullParamDriven => _fullParamOwned;
    public bool IsAnimationOwned => _clipOwned || _mouthOwned || _fullParamOwned;
    public bool IsReady => _faceAnimator != null &&
                           _faceAnimator.runtimeAnimatorController != null &&
                           _availableHashes.Count > 0;
    public string ControllerName =>
        _faceAnimator != null && _faceAnimator.runtimeAnimatorController != null
            ? _faceAnimator.runtimeAnimatorController.name
            : "(none)";
    public int AvailableStandardParameterCount { get; private set; }
    public float GazeX => _gazeX;
    public float GazeY => _gazeY;

    public void Bind(GameObject headRoot, Animator faceAnimator)
    {
        if (_headRoot == headRoot && _faceAnimator == faceAnimator)
            return;

        _headRoot = headRoot;
        _faceAnimator = faceAnimator;
        _availableHashes.Clear();
        _eyeMaterials.Clear();
        BindMouthRest(headRoot);
        AvailableStandardParameterCount = 0;

        foreach (var name in StandardParameters)
            if (!_values.ContainsKey(name))
                _values.Add(name, 0f);

        if (_faceAnimator != null)
        {
            _faceAnimator.enabled = true;
            _faceAnimator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            for (var layer = 0; layer < _faceAnimator.layerCount; layer++)
                _faceAnimator.SetLayerWeight(layer, 1f);
            // Character.SetupAnimator explicitly enters these five authored
            // states. Do the same instead of relying on a first-frame default
            // transition after an AssetBundle prefab was instantiated.
            var statePaths = new[]
            {
                "FaceCustom.FaceCustom",
                "FaceMouth.Mouth",
                "FaceEyeL.EyeLidL",
                "FaceEyeR.EyeLidR",
                "FaceEyebrow.Eyebrow"
            };
            for (var layer = 0; layer < Mathf.Min(_faceAnimator.layerCount, statePaths.Length); layer++)
            {
                var stateHash = Animator.StringToHash(statePaths[layer]);
                if (_faceAnimator.HasState(layer, stateHash))
                    _faceAnimator.Play(stateHash, layer, 0f);
            }
            foreach (var parameter in _faceAnimator.parameters)
                if (parameter.type == AnimatorControllerParameterType.Float)
                    _availableHashes.Add(parameter.nameHash);
            foreach (var name in StandardParameters)
                if (_availableHashes.Contains(Animator.StringToHash(name)))
                    AvailableStandardParameterCount++;
        }

        CacheEyeMaterials();
        _nextBlinkTime = Time.unscaledTime + UnityEngine.Random.Range(FirstBlinkMin, FirstBlinkMax);
        _blinkStartTime = -1f;
        _gazeDirty = true;
        ApplyNow();

        Debug.Log(
            $"[Face] Bound controller={ControllerName}, standardParams={AvailableStandardParameterCount}/{StandardParameters.Length}, " +
            $"layers={(_faceAnimator != null ? _faceAnimator.layerCount : 0)}, " +
            $"clips={(_faceAnimator != null && _faceAnimator.runtimeAnimatorController != null ? _faceAnimator.runtimeAnimatorController.animationClips.Length : 0)}, " +
            $"eyeMaterials={_eyeMaterials.Count}, mouthBindings={_mouthRest.Count}");
    }

    public float GetParameter(string name)
    {
        return name != null && _values.TryGetValue(name, out var value) ? value : 0f;
    }

    public void SetParameter(string name, float value)
    {
        if (string.IsNullOrEmpty(name) || BlocksManualWrite(name))
            return;
        _values[name] = Mathf.Clamp01(value);
        ApplyAnimatorParameters(GetBlinkWeight());
    }

    public void SetGaze(float x, float y)
    {
        // Gaze is independent iris UV; full-param path may overwrite via ApplyDrivenGaze.
        if (_clipOwned)
            return;
        x = Mathf.Clamp(x, -1f, 1f);
        y = Mathf.Clamp(y, -1f, 1f);
        if (Mathf.Approximately(_gazeX, x) && Mathf.Approximately(_gazeY, y))
            return;
        _gazeX = x;
        _gazeY = y;
        _gazeDirty = true;
    }

    public void SetMouth(string parameter, float value = 1f)
    {
        if (_clipOwned || _mouthOwned || _fullParamOwned)
            return;
        ClearGroup(MouthParameters);
        if (!string.IsNullOrEmpty(parameter))
            SetParameter(parameter, value);
        else
            ApplyAnimatorParameters(GetBlinkWeight());
    }

    public void SetEyes(float leftClose, float rightClose, float leftSmile = 0f, float rightSmile = 0f)
    {
        if (_clipOwned || _fullParamOwned)
            return;
        _values["EyeLClose"] = Mathf.Clamp01(leftClose);
        _values["EyeRClose"] = Mathf.Clamp01(rightClose);
        _values["EyeLSmile"] = Mathf.Clamp01(leftSmile);
        _values["EyeRSmile"] = Mathf.Clamp01(rightSmile);
        ApplyAnimatorParameters(GetBlinkWeight());
    }

    public void BlinkNow()
    {
        // Manual blink blocked under clip/full ownership; driven events use ForceBlink.
        if (_clipOwned || _fullParamOwned)
            return;
        ForceBlink();
    }

    /// <summary>ExpressionEvent Blink / BlinkSmile — works while full-param owns face.</summary>
    public void ForceBlink()
    {
        if (_clipOwned || _pauseFaceAnimator)
            return;
        _blinkStartTime = Time.unscaledTime;
    }

    /// <summary>
    /// Body-animation companion face clips drive face bones via SampleAnimation.
    /// Pause FaceAnimation parameter driving for the duration of that clip.
    /// </summary>
    public void BeginClipDrivenExpression()
    {
        CaptureSavedIfNeeded();
        ClearAllValues(apply: true);
        _clipOwned = true;
        _mouthOwned = false;
        _fullParamOwned = false;
        AutoBlink = false;
        _pauseFaceAnimator = true;
        if (_faceAnimator != null)
            _faceAnimator.enabled = false;
        Debug.Log("[Face] Clip-driven expression ON (manual FaceAnimation params paused)");
    }

    /// <summary>
    /// Live LipSyncTable owns mouth floats only. Keep FaceAnimation + auto-blink.
    /// </summary>
    public void BeginMouthDrivenExpression()
    {
        CaptureSavedIfNeeded();
        ClearGroup(MouthParameters);
        _mouthOwned = true;
        _pauseFaceAnimator = false;
        // Live still needs blink/eye life unless ExpressionEvent takes full ownership.
        if (!_fullParamOwned)
            AutoBlink = true;
        if (_faceAnimator != null)
            _faceAnimator.enabled = true;
        ApplyAnimatorParameters(GetBlinkWeight());
        Debug.Log("[Face] Mouth-driven expression ON (LipSync owns mouth; blink/eyes free)");
    }

    /// <summary>
    /// Backward-compatible alias: old callers meant LipSync/FaceAnimParam path.
    /// Prefer mouth-only so Live faces do not freeze eyelids.
    /// </summary>
    public void BeginParamDrivenExpression()
    {
        BeginMouthDrivenExpression();
    }

    /// <summary>
    /// ExpressionEvent / FaceAnimParam timeline owns eye/brow/custom (and may mute auto-blink).
    /// </summary>
    public void BeginFullParamDrivenExpression(bool keepAutoBlink = false)
    {
        CaptureSavedIfNeeded();
        _fullParamOwned = true;
        _pauseFaceAnimator = false;
        AutoBlink = keepAutoBlink;
        if (!keepAutoBlink)
            _blinkStartTime = -1f;
        if (_faceAnimator != null)
            _faceAnimator.enabled = true;
        Debug.Log($"[Face] Full param-driven expression ON (autoBlink={keepAutoBlink})");
    }

    public void EndClipDrivenExpression()
    {
        if (!_clipOwned)
            return;
        _clipOwned = false;
        _pauseFaceAnimator = false;
        RestoreIfIdle();
        Debug.Log("[Face] Clip-driven expression OFF");
    }

    public void EndParamDrivenExpression()
    {
        EndMouthDrivenExpression();
        EndFullParamDrivenExpression();
    }

    public void EndMouthDrivenExpression()
    {
        if (!_mouthOwned)
            return;
        _mouthOwned = false;
        ClearGroup(MouthParameters);
        RestoreIfIdle();
        Debug.Log("[Face] Mouth-driven expression OFF");
    }

    public void EndFullParamDrivenExpression()
    {
        if (!_fullParamOwned)
            return;
        _fullParamOwned = false;
        RestoreIfIdle();
        Debug.Log("[Face] Full param-driven expression OFF");
    }

    void CaptureSavedIfNeeded()
    {
        if (IsAnimationOwned)
            return;
        _savedAutoBlink = AutoBlink;
        _savedFaceAnimatorEnabled = _faceAnimator != null && _faceAnimator.enabled;
    }

    void RestoreIfIdle()
    {
        if (IsAnimationOwned)
        {
            if (_faceAnimator != null && !_pauseFaceAnimator)
                _faceAnimator.enabled = true;
            ApplyAnimatorParameters(GetBlinkWeight());
            return;
        }

        _pauseFaceAnimator = false;
        AutoBlink = _savedAutoBlink;
        if (_faceAnimator != null)
            _faceAnimator.enabled = _savedFaceAnimatorEnabled;
        _nextBlinkTime = Time.unscaledTime + UnityEngine.Random.Range(FirstBlinkMin, FirstBlinkMax);
        ApplyNow();
        Debug.Log("[Face] Animation-driven expression fully OFF (manual restored)");
    }

    void ClearAllValues(bool apply)
    {
        foreach (var name in StandardParameters)
            _values[name] = 0f;
        _blinkStartTime = -1f;
        if (!apply || _faceAnimator == null)
            return;
        if (!_faceAnimator.enabled && !_pauseFaceAnimator)
            _faceAnimator.enabled = true;
        if (_faceAnimator.enabled)
            ApplyAnimatorParameters(0f);
    }

    bool BlocksManualWrite(string name)
    {
        if (_clipOwned)
            return true;
        if (_fullParamOwned)
            return true;
        if (_mouthOwned && IsMouthParameter(name))
            return true;
        return false;
    }

    static bool IsMouthParameter(string name)
    {
        for (var i = 0; i < MouthParameters.Length; i++)
            if (MouthParameters[i] == name)
                return true;
        return false;
    }

    /// <summary>
    /// Sample AIUEO (+ optional serious mouth) from a Live LipSyncTable frame.
    /// Does not clear eye/brow; blink still applied on top.
    /// </summary>
    public void ApplyDrivenLip(float a, float i, float u, float e, float o, float serious = 0f)
    {
        if (_clipOwned || _pauseFaceAnimator)
            return;
        if (!_mouthOwned && !_fullParamOwned)
            return;

        ClearGroup(MouthParameters);
        _values["Mouth_A"] = Mathf.Clamp01(a);
        _values["Mouth_I"] = Mathf.Clamp01(i);
        _values["Mouth_U"] = Mathf.Clamp01(u);
        _values["Mouth_E"] = Mathf.Clamp01(e);
        _values["Mouth_O"] = Mathf.Clamp01(o);
        if (serious > 0f)
            _values["MouthSerious"] = Mathf.Clamp01(serious);
        // Always compose blink weight (auto or ForceBlink from ExpressionEvent).
        ApplyAnimatorParameters(GetBlinkWeight());
    }

    public void ApplyDrivenEyes(float leftClose, float rightClose, float leftSmile = 0f, float rightSmile = 0f)
    {
        if (_clipOwned || _pauseFaceAnimator)
            return;
        SetDrivenEyes(leftClose, rightClose, leftSmile, rightSmile);
        ApplyAnimatorParameters(GetBlinkWeight());
    }

    void SetDrivenEyes(float leftClose, float rightClose, float leftSmile, float rightSmile)
    {
        _values["EyeLClose"] = Mathf.Clamp01(leftClose);
        _values["EyeRClose"] = Mathf.Clamp01(rightClose);
        _values["EyeLSmile"] = Mathf.Clamp01(leftSmile);
        _values["EyeRSmile"] = Mathf.Clamp01(rightSmile);
    }

    internal void ApplyDrivenEyesAndBrows(Vector4 eyes, Vector3 brows, Vector2 additions)
    {
        if (_clipOwned || _pauseFaceAnimator)
            return;
        SetDrivenEyes(eyes.x, eyes.y, eyes.z, eyes.w);
        _values["EyeBrowSerious"] = brows.x;
        _values["EyeBrowSad"] = brows.y;
        _values["EyeBrowUnique"] = brows.z;
        _values["EyeBrowUp"] = additions.x;
        _values["EyeBrowDown"] = additions.y;
        ApplyAnimatorParameters(GetBlinkWeight());
    }

    public void ApplyDrivenBrows(string browParameter, float value = 1f)
    {
        if (_clipOwned || _pauseFaceAnimator)
            return;
        ClearGroup(BrowParameters);
        if (!string.IsNullOrEmpty(browParameter))
            _values[browParameter] = Mathf.Clamp01(value);
        ApplyAnimatorParameters(GetBlinkWeight());
    }

    public void ApplyDrivenGaze(float x, float y)
    {
        if (_clipOwned)
            return;
        _gazeX = Mathf.Clamp(x, -1f, 1f);
        _gazeY = Mathf.Clamp(y, -1f, 1f);
        _gazeDirty = true;
        ApplyGaze();
    }

    public void SetPreset(string preset)
    {
        if (IsAnimationOwned)
            return;
        ResetExpression(keepGaze: true);
        switch ((preset ?? "").ToLowerInvariant())
        {
            case "smile":
                _values["EyeBrowUp"] = 0.18f;
                _values["Mouth_A"] = 0.55f;
                break;
            case "serious":
                _values["EyeBrowSerious"] = 0.8f;
                _values["MouthSerious"] = 0.5f;
                break;
            case "sad":
                _values["EyeBrowSad"] = 0.9f;
                _values["MouthShy"] = 0.28f;
                break;
            case "angry":
                _values["EyeBrowSerious"] = 1f;
                _values["MouthAnger"] = 0.8f;
                break;
            case "surprise":
                _values["EyeBrowUp"] = 1f;
                _values["MouthSurprise"] = 1f;
                break;
            case "shy":
                _values["EyeBrowSad"] = 0.35f;
                _values["MouthShy"] = 0.75f;
                _values["EyeLSmile"] = 0.25f;
                _values["EyeRSmile"] = 0.25f;
                break;
            case "unique":
                _values["EyeBrowUnique"] = 1f;
                break;
        }
        ApplyNow();
    }

    public void ResetExpression(bool keepGaze = false)
    {
        if (IsAnimationOwned)
            return;
        foreach (var name in StandardParameters)
            _values[name] = 0f;
        _blinkStartTime = -1f;
        if (!keepGaze)
        {
            _gazeX = 0f;
            _gazeY = 0f;
            _gazeDirty = true;
        }
        ApplyNow();
    }

    void Update()
    {
        if (_headRoot == null || _faceAnimator == null)
        {
            var loader = CharacterLoader.Instance;
            if (loader != null && loader.CurrentHead != null)
                Bind(loader.CurrentHead, loader.CurrentFaceAnimator);
        }

        // Bone companion owns hierarchy; only iris UV may still update.
        if (_clipOwned)
        {
            if (_gazeDirty)
                ApplyGaze();
            return;
        }

        var now = Time.unscaledTime;
        // Full param timeline can mute auto-blink; mouth-only Live keeps it.
        if (_timelineBlinks == null && AutoBlink && !_fullParamOwned && _blinkStartTime < 0f && now >= _nextBlinkTime)
            _blinkStartTime = now;

        if (_gazeDirty)
            ApplyGaze();

        if (_blinkStartTime >= 0f && now - _blinkStartTime >= BlinkDuration)
        {
            _blinkStartTime = -1f;
            _nextBlinkTime = now + UnityEngine.Random.Range(BlinkRestMin, BlinkRestMax);
        }
    }

    // After body graph (9100) + face-rig glue (9200). Compose mouth/blink/eyes
    // onto FaceAnimation once the head bones sit on the body Head this frame.
    void LateUpdate()
    {
        if (_clipOwned || _pauseFaceAnimator)
            return;
        ApplyAnimatorParameters(GetBlinkWeight());
        if (_gazeDirty)
            ApplyGaze();
    }

    public void ApplyNow()
    {
        if (!_clipOwned)
            ApplyAnimatorParameters(GetBlinkWeight());
        ApplyGaze();
    }

    internal void UseTimelineBlink(double duration, int seed)
    {
        // A character keeps the same blink times when playback is paused,
        // scrubbed, looped or recorded frame by frame.
        _timelineBlinks = new List<float>();
        var random = new System.Random(seed);
        var time = Mathf.Lerp(FirstBlinkMin, FirstBlinkMax, (float)random.NextDouble());
        for (; time < duration; time += BlinkDuration + Mathf.Lerp(BlinkRestMin, BlinkRestMax, (float)random.NextDouble()))
            _timelineBlinks.Add(time);
    }

    internal void SetTimelineBlinkTime(double time) => _timelineBlinkTime = (float)time;

    float GetBlinkWeight()
    {
        if (_timelineBlinks != null)
        {
            if (!AutoBlink || _fullParamOwned) return 0f;
            var index = _timelineBlinks.BinarySearch(_timelineBlinkTime);
            if (index < 0) index = ~index - 1;
            return index < 0 ? 0f : EvaluateBlink(_timelineBlinkTime - _timelineBlinks[index]);
        }
        if (_blinkStartTime < 0f)
            return 0f;
        return EvaluateBlink(Time.unscaledTime - _blinkStartTime);
    }

    static float EvaluateBlink(float elapsed)
    {
        // Hold the closed pose for 40 ms, so frame sampling can actually
        // reach full closure instead of just nearing an instantaneous peak.
        var travel = Mathf.Min(elapsed, BlinkDuration - elapsed) / BlinkTravelTime;
        return Mathf.SmoothStep(0f, 1f, travel);
    }

    void ApplyAnimatorParameters(float blinkWeight)
    {
        // Bone companions pause the animator; param-driven path keeps it on.
        if (_pauseFaceAnimator || _faceAnimator == null || !_faceAnimator.enabled)
            return;

        foreach (var pair in _values)
        {
            var hash = Animator.StringToHash(pair.Key);
            if (!_availableHashes.Contains(hash))
                continue;
            var value = pair.Value;
            if (pair.Key == "EyeLClose" || pair.Key == "EyeRClose")
                value = Mathf.Max(value, blinkWeight);
            _faceAnimator.SetFloat(hash, value);
        }

        // Always force-evaluate. FaceAnimation is a separate Animator from the
        // body playable graph; without Update(0) blink/mouth stay latent until
        // the next automatic tick (and LateUpdate writers would lose a frame).
        _faceAnimator.Update(0f);
        RestoreUnwrittenMouthShapes();
    }

    void BindMouthRest(GameObject head)
    {
        _mouthRest.Clear();
        if (head == null) return;
        foreach (var renderer in head.GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var mesh = renderer.sharedMesh;
            if (mesh == null || !MouthChannels.TryGetValue(renderer.name, out var channels)) continue;
            for (int i = 0; i < mesh.blendShapeCount; i++)
            {
                var hash = unchecked((uint)Animator.StringToHash(mesh.GetBlendShapeName(i)));
                var owner = hash != 0 ? Array.IndexOf(channels, hash) : -1;
                if (owner >= 0)
                    _mouthRest.Add((renderer, i, owner, renderer.GetBlendShapeWeight(i)));
            }
        }
    }

    void RestoreUnwrittenMouthShapes()
    {
        var active = 0;
        for (int i = 0; i < MouthParameters.Length; i++)
            if (GetParameter(MouthParameters[i]) > 0f)
                active |= 1 << i;
        // The authored direct tree uses Write Defaults OFF. In Unity a track
        // with zero weight stops writing its property, leaving the old pose.
        // Apply rest only to inactive channels after Unity evaluates the tree.
        foreach (var (renderer, channel, owner, rest) in _mouthRest)
            if ((active & (1 << owner)) == 0 && renderer != null && renderer.GetBlendShapeWeight(channel) != rest)
                renderer.SetBlendShapeWeight(channel, rest);
    }

    void CacheEyeMaterials()
    {
        if (_headRoot == null)
            return;
        var seen = new HashSet<Material>();
        foreach (var renderer in _headRoot.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null) continue;
            var materials = renderer.materials;
            foreach (var material in materials)
            {
                if (material == null || !material.HasProperty("_IrisUV") || !seen.Add(material))
                    continue;
                _eyeMaterials.Add(new EyeMaterial
                {
                    material = material,
                    restIrisUv = material.GetVector("_IrisUV")
                });
            }
        }
    }

    void ApplyGaze()
    {
        var offset = new Vector4(_gazeX * 0.075f, _gazeY * 0.055f, 0f, 0f);
        foreach (var eye in _eyeMaterials)
            if (eye.material != null)
                eye.material.SetVector("_IrisUV", eye.restIrisUv + offset);
        _gazeDirty = false;
    }

    internal void CopyRestEyeMaterialsTo(GameObject clone, List<Material> materialsToRelease)
    {
        if (_eyeMaterials.Count == 0)
            return;
        var restUvs = new Dictionary<Material, Vector4>();
        foreach (var eye in _eyeMaterials)
            if (eye.material != null)
                restUvs.Add(eye.material, eye.restIrisUv);
        var copies = new Dictionary<Material, Material>();
        foreach (var renderer in clone.GetComponentsInChildren<Renderer>(true))
        {
            var materials = renderer.sharedMaterials;
            var changed = false;
            for (var i = 0; i < materials.Length; i++)
            {
                var material = materials[i];
                if (material == null || !restUvs.TryGetValue(material, out var restUv) ||
                    material.GetVector("_IrisUV") == restUv)
                    continue;
                if (!copies.TryGetValue(material, out var copy))
                {
                    copy = new Material(material) { name = material.name };
                    copy.SetVector("_IrisUV", restUv);
                    copies.Add(material, copy);
                    materialsToRelease.Add(copy);
                }
                materials[i] = copy;
                changed = true;
            }
            if (changed)
                renderer.sharedMaterials = materials;
        }
    }

    void ClearGroup(string[] names)
    {
        foreach (var name in names)
            _values[name] = 0f;
    }
}
