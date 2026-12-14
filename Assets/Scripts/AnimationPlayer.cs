using System.Collections.Generic;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
#if UNITY_EDITOR
using UnityEditor;
#endif

// Facial composition stays late; the body graph is evaluated separately in
// PrismAnimationPreviewLoop, before Spring/Magica consume this frame's pose.
[DefaultExecutionOrder(9100)]
public sealed partial class AnimationPlayer : MonoBehaviour
{
    public static AnimationPlayer Instance { get; private set; }
    public AnimationClip CurrentClip => _currentClip;
    public bool IsPreviewActive =>
        _playRoutine != null || _directSampleFallback || _standaloneLipClip != null || (_graph.IsValid() && _graph.IsPlaying());
    internal bool HasBodyPreview(GameObject model) =>
        model != null && _playingModel == model && _currentClip != null && (_directSampleFallback || _graph.IsValid());
    // Runtime FBX export temporarily takes ownership of the preview clock so
    // it can evaluate an exact sample time, then lets the normal LateUpdate
    // pass (and Magica's own PlayerLoop callbacks) finish the frame.  Keeping
    // this state here is important: driving a separate clone does not produce
    // the same post-physics pose that the user sees in the viewer.
    public bool ExternalBakeCaptureActive => _externalBakeCapture;
    public bool PreviewFootStabilizer
    {
        get => previewFootStabilizer;
        set
        {
            previewFootStabilizer = value;
            if (!previewFootStabilizer)
                _gameMotionStabilizerActive = false;
        }
    }

    [Header("Preview")]
    [SerializeField] private bool previewFootStabilizer = true;

    enum SupportFoot { None, Left, Right }

    private Animation _animation;
    private Animator _animator;
    private AnimationClip _currentClip;
    private readonly Dictionary<string, AnimationClip> _clipCache = new Dictionary<string, AnimationClip>(System.StringComparer.OrdinalIgnoreCase);
    private Coroutine _playRoutine;
    internal bool PreviewSelectionPending => _playRoutine != null;
    private int _playGeneration;
    private int _boundedPreviewOwner = -1;
    private double _boundedPreviewEnd;
    private bool _boundedPreviewPaused;
    private Func<double> _boundedPreviewTime;
    private (double time, double anchor, Action sampleAnchor)? _boundedSeek;
    private PlayableGraph _graph;
    private AnimationClipPlayable _clipPlayable;
    private double _loopDuration;
    private double _sampleTime;
    private readonly PrismAnimationClock _previewClock = new();
    private bool _directSampleFallback;
    private bool _externalBakeCapture;
    private bool _externalBakeRealtime;
    private float _externalBakeStep = 1f / 30f;
    private bool _liveFrameBakeCapture;
    private float _liveFrameBakeStep = 1f / 30f;
    private bool _naturalPreviewBakeCapture;
    private float _naturalPreviewBakeStep = 1f / 60f;
    private Animator _externalBakeAnimator;
    private RuntimeAnimatorController _externalBakePreviousController;
    private readonly List<Transform> _externalBakeBodyTransforms = new();
    private readonly Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> _externalBakeBodyPose = new();
    private GameObject _playingModel;
    private Transform _previewHips;
    private Vector3 _previewHipsLocalPosition;
    private Vector3 _previewHipsLocalScale;
    private readonly Dictionary<Transform, (Vector3 position, Quaternion rotation, Vector3 scale)> _previewRootRest = new();
    private bool _lockPreviewRootTransforms;
    private int _debugUpdateFramesRemaining;
    private int _debugUpdateFrameCount;
    private bool _gameMotionStabilizerActive;
    private PRISM.HumanoidIKEvent _gameHumanoidIKEvent;
    private bool _gameHumanoidIKActive;
    private GameFootPlantIK _footPlantIK;
    private Transform _leftFoot;
    private Transform _rightFoot;
    private Vector3 _leftFootPrevious;
    private Vector3 _rightFootPrevious;
    private Vector3 _supportFootAnchor;
    private SupportFoot _supportFoot;
    private float _previewGroundY;
    private Vector3 _previewModelStartPosition;
    private bool _gameRootAnimationActive;
    private bool _gameRootAnimationPlaybackEnabled;
    // The original PRISM player applies RootAnimation to the character root.
    // The live 019_FuySOS instance was verified to have useTimelineTime=true
    // and rootScaling=true, so keeping these curves locked creates treadmill
    // motion and is not equivalent to the game.
    // RootAnimation is an authored part of the game animation and must also be
    // active in ordinary viewer playback. Exporters may pass force flags when
    // sampling a detached clone.
    private static readonly bool ApplyGameRootTranslationInViewer = false;
    private static readonly bool ApplyGameRootRotationInViewer = false;
    private Transform _gameRootAnimationTarget;
    private Vector3 _gameRootAnimationStartPosition;
    private Quaternion _gameRootAnimationStartRotation;
    private Vector3 _gameRootAnimationInitialPosition;
    private Quaternion _gameRootAnimationInitialRotation;
    private float _gameRootAnimationScale = 1f;
    private GameRootAnimationData _gameRootAnimationData;
    private string _gameRootAnimationLookupName;
    private readonly Dictionary<string, GameRootAnimationData> _gameRootAnimationCache =
        new(StringComparer.OrdinalIgnoreCase);

    // Body companion face tracks (*_Exp / *_facial). Sampled onto the head
    // hierarchy in sync with body preview time; separate from FaceAnimation params.
    private AnimationClip _faceCompanionClip;
    private string _faceCompanionSource;
    private GameObject _faceSampleRoot;
    private bool _faceCompanionActive;
    private readonly Dictionary<string, (string bundleName, string clipName)> _faceCompanionLookupCache =
        new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, (string bundleName, string clipName)> _faceCompanionIndex;

    // Live song LipSyncTable (e.g. fuysos_fuyuko). Writes Mouth_A/I/U/E/O each frame.
    private PRISM.LipSyncTable _lipSyncTable;
    private string _lipSyncSource;
    private bool _lipSyncActive;
    private readonly Dictionary<string, (string bundleName, string assetName)> _lipSyncLookupCache =
        new(StringComparer.OrdinalIgnoreCase);

    // Live ExpressionEvent / FaceAnimParam (blink, brow, gaze, FaceCustom).
    // Local packs often lack these; loader stays ready. Without them, mouth-only
    // LipSync keeps auto-blink as "default face life".
    private PRISM.ExpressionEventData _expressionEventData;
    private string _expressionEventSource;
    private bool _expressionEventActive;
    private PrismSosExpressions _sosExpressions;
    internal bool HasAuthoredSosEyelids => _sosExpressions != null;
    internal PrismSosExpressions SosExpressions => _sosExpressions;
    private bool UsesExpressionEvents => _expressionEventActive || HasAuthoredSosEyelids;
    private readonly List<CompiledExpressionEvent> _expressionEvents = new();
    private int _expressionLastEyelidIndex = -1;
    private int _expressionLastBrowIndex = -1;
    private int _expressionLastGazeIndex = -1;
    private int _expressionLastMouthIndex = -1;
    private PRISM.FaceAnimParamCurve _faceAnimParamCurve;
    private string _faceAnimParamSource;
    private bool _faceAnimParamActive;
    private bool _liveFullFaceActive;
    private readonly Dictionary<string, (string bundleName, string assetName)> _expressionEventLookupCache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string bundleName, string assetName)> _faceAnimParamLookupCache =
        new(StringComparer.OrdinalIgnoreCase);

    // O(1) reverse index: normalized asset/container name → first non-scene bundle.
    // Full linear scans over ~48k catalog entries were freezing Play (~60s+).
    private Dictionary<string, (string bundleName, string assetName)> _assetNameIndex;
    private int _assetNameIndexSourceCount = -1;

    private sealed class CompiledExpressionEvent
    {
        public PRISM.ExpressionMoveType MoveType;
        public int StartFrame;
        public int Arg1;
        public int Arg2;
        public int FrameRate = 60;
    }

    private sealed class GameRootAnimationData
    {
        public string Source;
        public string BundleName;
        public bool Root;
        public bool RootScaling;
        public AnimationCurve PosX;
        public AnimationCurve PosY;
        public AnimationCurve PosZ;
        public AnimationCurve RotX;
        public AnimationCurve RotY;
        public AnimationCurve RotZ;
        public AnimationCurve RotW;

        public bool HasPosition => PosX != null || PosY != null || PosZ != null;
        public bool HasRotation => RotX != null || RotY != null || RotZ != null || RotW != null;
        public bool HasAnyCurve => HasPosition || HasRotation;
    }

    void Awake()
    {
        if (Instance != null) { Destroy(gameObject); return; }
        Instance = this;
        PrismAnimationPreviewLoop.EnsureInstalled();
    }

    bool RejectIncompatibleSDMotion(string name)
    {
        if (!PrismAnimationClipCatalog.IsSDMotionName(name)) return false;
        LastPlaybackError = "这是 Q版/SD 专用动作，不适用于当前常规比例角色，未改变正在播放的动作：" + name;
        Debug.LogWarning("[AnimPlayer] " + LastPlaybackError);
        return true;
    }

    public void PlayAsync(string bundleName, string clipName, bool requireHumanoid = false)
    {
        if (RejectIncompatibleSDMotion(clipName)) return;
        QueuePreview(bundleName, clipName, requireHumanoid, null);
    }

    internal int PlaySosOpeningAsync() => QueuePreview(PrismSosOpeningMotion.ClipBundle,
        PrismSosOpeningMotion.Clip, true, PrismSosOpeningMotion.LastTime, PrismLiveCatalog.Sos);

    internal int PlaySosStageVideoAsync(Func<double> readTime) => QueuePreview(PrismSosOpeningMotion.ClipBundle,
        PrismSosOpeningMotion.Clip, true, PrismSosOpeningMotion.PreviewEndTime, PrismLiveCatalog.Sos, readTime);

    internal int PlaySoloLiveAsync(PrismLiveCatalog.Row live, Func<double> readTime) =>
        QueuePreview(live.bodyBundle, live.bodyClip, true, live.Duration, live, readTime);

    internal bool IsBoundedPreviewPending(int owner) => owner == _playGeneration && _playRoutine != null;
    internal bool TryReadBoundedPreview(int owner, out double seconds)
    {
        seconds = 0d;
        if (owner != _playGeneration || owner != _boundedPreviewOwner ||
            !_graph.IsValid() || !_clipPlayable.IsValid() || _playingModel != CharacterLoader.Instance?.CurrentModel)
            return false;
        seconds = _clipPlayable.GetTime();
        return true;
    }

    internal void EndBoundedPreview(int owner)
    {
        if (owner != _playGeneration) return;
        if (owner == _boundedPreviewOwner) Stop();
        else if (_playRoutine != null) CancelPreviewSelection();
    }

    internal bool SetBoundedPreviewPaused(int owner, bool paused)
    {
        if (!TryReadBoundedPreview(owner, out _)) return false;
        _boundedPreviewPaused = paused;
        _previewClock.Reset(Time.realtimeSinceStartupAsDouble);
        return true;
    }

    internal bool QueueBoundedPreviewSeek(int owner, double time, double anchor, Action sampleAnchor)
    {
        if (!TryReadBoundedPreview(owner, out _) || !_boundedPreviewPaused ||
            !double.IsFinite(time) || anchor < 0d || anchor > time || time > _boundedPreviewEnd)
            return false;
        _boundedSeek = (time, anchor, sampleAnchor);
        return true;
    }

    internal bool IsBoundedSeekPending(int owner) => owner == _boundedPreviewOwner && _boundedSeek.HasValue;

    int QueuePreview(string bundleName, string clipName, bool requireHumanoid, double? endTime,
        PrismLiveCatalog.Row live = null, Func<double> readTime = null)
    {
        CancelPreviewSelection();
        var owner = _playGeneration;
        _playRoutine = StartCoroutine(PlayRoutine(bundleName, clipName, owner, requireHumanoid, endTime, live, readTime));
        return owner;
    }

    private void CancelPreviewSelection()
    {
        ++_playGeneration;
        if (_playRoutine != null) StopCoroutine(_playRoutine);
        _playRoutine = null;
    }

    System.Collections.IEnumerator PlayRoutine(string bundleName, string clipName, int generation, bool requireHumanoid,
        double? endTime, PrismLiveCatalog.Row live, Func<double> readTime)
    {
        if (!gameObject.activeSelf)
            gameObject.SetActive(true);
        enabled = true;

        // Yield one frame so UI click feedback paints before AB IO.
        yield return null;
        if (generation != _playGeneration)
            yield break;

        var bodySource = PrismBodyAnimationCatalog.Find(CharacterDatabase.Instance?.AllEntries, clipName);
        if (bodySource != null)
        {
            bundleName = bodySource.entry.BundleName;
            clipName = bodySource.clipName;
        }
        // Prefetch clip AB asynchronously (deps usually unnecessary for pure clips).
        AssetBundle ab = null;
        if (BundleManager.Instance != null)
        {
            if (bodySource != null)
                yield return BundleManager.Instance.LoadWithDepsAsync(bundleName, loaded => ab = loaded, spreadDeps: true);
            else
                yield return BundleManager.Instance.LoadOnlyAsync(bundleName, loaded => ab = loaded);
            if (ab == null)
                yield return BundleManager.Instance.LoadWithDepsAsync(bundleName, loaded => ab = loaded, spreadDeps: true);
        }
        if (generation != _playGeneration)
            yield break;
        if (ab == null)
        {
            Debug.LogWarning($"[AnimPlayer] Async play failed to open bundle: {bundleName}");
            _playRoutine = null;
            yield break;
        }

        if (CharacterLoader.Instance != null)
            yield return CharacterLoader.Instance.EnsureLiveSceneControlsForClipAsync(clipName);
        if (generation != _playGeneration)
            yield break;

        // Cache hit path still goes through Play which does lightweight setup.
        try
        {
            Play(bundleName, clipName, requireHumanoid, live);
            if (endTime.HasValue && LastPlaybackError == null && generation == _playGeneration)
            {
                if (_graph.IsValid() && _clipPlayable.IsValid() && _currentClip != null &&
                    string.Equals(_currentClip.name, live.bodyClip, StringComparison.OrdinalIgnoreCase) &&
                    _currentClip.length >= endTime.Value && _lipSyncActive && (!live.IsSos || HasAuthoredSosEyelids))
                {
                    _boundedPreviewOwner = generation;
                    _boundedPreviewEnd = endTime.Value;
                    _boundedPreviewTime = readTime;
                }
                else
                {
                    Stop();
                    LastPlaybackError = "Live 原动作名称、时长或表情绑定不匹配：" + clipName;
                }
            }
        }
        finally { if (generation == _playGeneration) _playRoutine = null; }
    }

    public void Play(string bundleName, string clipName, bool requireHumanoid = false) =>
        Play(bundleName, clipName, requireHumanoid, null);

    private void Play(string bundleName, string clipName, bool requireHumanoid, PrismLiveCatalog.Row live)
    {
        if (RejectIncompatibleSDMotion(clipName)) return;

        if (!gameObject.activeSelf)
            gameObject.SetActive(true);
        enabled = true;

        var model = CharacterLoader.Instance.CurrentModel;
        if (model == null) return;

        var playSw = System.Diagnostics.Stopwatch.StartNew();
        var requestedClipName = clipName;
        var rootAnimationLookupName = clipName;
        var bodySource = PrismBodyAnimationCatalog.Find(CharacterDatabase.Instance?.AllEntries, clipName);
        if (bodySource != null)
        {
            if (bundleName != bodySource.entry.BundleName)
                Debug.Log($"[AnimPlayer] Game body source: {clipName}/{bundleName} -> {bodySource.container}/{bodySource.entry.BundleName}");
            bundleName = bodySource.entry.BundleName;
            clipName = bodySource.clipName;
        }
        var liveBodyPlayback = false;
        if (TryResolveLiveBodyAnimation(bundleName, clipName, out var resolvedBundleName, out var resolvedClipName, out var resolvedRootName))
        {
            liveBodyPlayback = true;
            Debug.Log($"[AnimPlayer] Live body override: requested='{clipName}'/{bundleName}, " +
                      $"body='{resolvedClipName}'/{resolvedBundleName}, root='{resolvedRootName}'");
            bundleName = resolvedBundleName;
            clipName = resolvedClipName;
            rootAnimationLookupName = resolvedRootName;
        }

        // Prefer LoadOnly first (clip usually self-contained); fall back to deps if needed.
        var ab = bodySource != null ? BundleManager.Instance.LoadWithDeps(bundleName) :
            BundleManager.Instance.LoadOnly(bundleName) ?? BundleManager.Instance.LoadWithDeps(bundleName);
        if (ab == null) return;
        var clip = LoadClip(ab, clipName, bundleName);
        if (clip == null)
        {
            Debug.LogWarning($"[AnimPlayer] Clip not found: {clipName} in {bundleName}");
            return;
        }

        // Also check the resolved asset, not just the requested alias/container.
        // A rejected selection must not stop/reset a valid running body graph.
        if (RejectIncompatibleSDMotion(clip.name)) return;
        LastPlaybackError = null;
        var role = PrismAnimationClipRoles.Record(bundleName, requestedClipName, clip);
        if (requireHumanoid && role != PrismAnimationClipRole.Humanoid)
        {
            LastPlaybackError = "实际资源不是人形身体动作，已阻止应用并从列表排除：" + clip.name;
            Debug.LogWarning("[AnimPlayer] " + LastPlaybackError);
            return;
        }
        PrismSosExpressions sosExpressions = null;
        if (live?.IsSos == true || (clip.name == PrismSosOpeningMotion.Clip &&
            string.Equals(bundleName, PrismSosOpeningMotion.ClipBundle, StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                if (clip.name != PrismSosOpeningMotion.Clip)
                    throw new InvalidOperationException("《SOS》表情轨绑定的身体动作不匹配");
                var manager = BundleManager.Instance;
                sosExpressions = PrismSosExpressions.Read(manager.EffectiveBundleRoot, manager.gameInstallRoot);
            }
            catch (Exception ex)
            {
                LastPlaybackError = "无法读取《SOS》原版表情事件：" + ex.Message;
                Debug.LogError("[AnimPlayer] " + LastPlaybackError);
                return;
            }
        }
        PRISM.LipSyncTable liveLip = null;
        if (live != null)
        {
            try
            {
                if (FindFacialController()?.IsReady != true)
                    throw new InvalidOperationException("当前角色缺少可驱动的表情骨架");
                liveLip = live.lip.Load();
            }
            catch (Exception ex)
            {
                LastPlaybackError = "无法绑定 Live 口型：" + ex.Message;
                Debug.LogError("[AnimPlayer] " + LastPlaybackError);
                return;
            }
        }
        if (role == PrismAnimationClipRole.Lip)
        {
            PlayStandaloneLip(clip);
            return;
        }
        StopStandaloneLip();
        // A generic scene/parameter clip must not reset unrelated human bones
        // if its bindings do not drive this character's body.
        EndExternalBakeCapture();
        StopGraph();
        RestorePlaybackPlacement();
        ResetGameRootAnimation();
        var genericRest = !clip.humanMotion ? CaptureGenericPreviewRest(model) : null;
        // The generated rest-pose Avatar passes isHuman/isValid but has a
        // different human reference frame (~90 degrees on the reported Toru
        // body). It must not retarget the game's clips. This applies to ALL
        // Humanoid clips, not just Live clips with a RootAnimation companion.
        if (clip.humanMotion && !CharacterLoader.Instance.UseGameHumanoidAvatarForPreview())
        {
            _currentClip = null;
            _playingModel = null;
            LastPlaybackError = "游戏人形 Avatar 无法加载，已停止播放以避免错误重定向";
            Debug.LogWarning("[AnimPlayer] " + LastPlaybackError);
            return;
        }
        _currentClip = clip;
        _playingModel = model;
        _sampleTime = 0d;
        _directSampleFallback = false;
        _gameMotionStabilizerActive = false;
        if (live == null)
            ConfigureFaceCompanion(clip, requestedClipName, rootAnimationLookupName);
        else
            ClearFaceCompanion();
        // Companion bone clips and parameter-driven faces are mutually exclusive.
        if (!_faceCompanionActive)
            ConfigureLiveFaceLayer(clip, requestedClipName, rootAnimationLookupName, sosExpressions, liveLip, live?.lip);
        _supportFoot = SupportFoot.None;
        _footPlantIK = model.GetComponent<GameFootPlantIK>();
        if (_footPlantIK != null)
            _footPlantIK.DisablePlanting();
        _animator = model.GetComponent<Animator>();
        if (_animator == null)
            _animator = model.AddComponent<Animator>();
        _animator.enabled = true;
        ConfigureGameRootAnimation(clip, model, rootAnimationLookupName);
        // The original RootAnimation component is evaluated independently of
        // Animator root motion. It is active for 019_FuySOS even though that
        // clip does not use the legacy live-body override path.
        _gameRootAnimationPlaybackEnabled = _gameRootAnimationActive;
        var avatar = _animator.avatar;
        // Unity's Animator root motion is still disabled.  PRISM does not use
        // Animator.applyRootMotion for these clips; RootAnimation writes its
        // own root curve at the end of the body/face update instead.
        _animator.applyRootMotion = false;
        _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        _animator.updateMode = AnimatorUpdateMode.UnscaledTime;
        // Head, hair and accessory loading reparents transforms below the body
        // skeleton after the Avatar was initially assigned. Refresh Animator's
        // transform handles before creating a new playable output.
        _animator.Rebind();
        _animator.Update(0f);
        var gameHumanoidIKActive = ConfigureGameHumanoidIK(model, clip);

        var currentHips = _animator.avatar != null && _animator.avatar.isHuman
            ? _animator.GetBoneTransform(HumanBodyBones.Hips)
            : null;
        _previewHips = currentHips;
        _previewRootRest.Clear();
        if (_previewHips != null)
        {
            _previewHipsLocalPosition = _previewHips.localPosition;
            _previewHipsLocalScale = _previewHips.localScale;
            for (var root = _previewHips.parent; root != null; root = root.parent)
            {
                if (ShouldLockPreviewAncestor(root, model.transform))
                    _previewRootRest[root] = (root.localPosition, root.localRotation, root.localScale);
                if (root == model.transform) break;
            }
        }
        // Humanoid Live clips carry their dance displacement as root motion.
        // Locking the model/root transform makes the graph update internally
        // while the visible character appears frozen or treadmill-sliding.
        _lockPreviewRootTransforms = _previewHips != null;

        _graph = PlayableGraph.Create("PrismAnimationPreview");
        // Drive the preview graph manually.  In the editor/Game view the normal
        // GameTime graph can be starved by pause/focus/timescale state, which
        // looks exactly like "button was clicked but the model stayed in T-pose".
        _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
        _clipPlayable = AnimationClipPlayable.Create(_graph, clip);
        // Do not use Unity's generic Humanoid FootIK for preview.  PRISM uses
        // its own HumanoidIKEvent target pass; Unity's built-in solver guesses
        // different foot targets and can fold the legs upward on these clips.
        // A standalone AnimationClip normally does not include those game IK
        // target objects, so preview must stay raw unless a Timeline scene is
        // explicitly loaded and evaluated.
        _clipPlayable.SetApplyFootIK(false);
        _clipPlayable.SetApplyPlayableIK(gameHumanoidIKActive);
        _clipPlayable.SetSpeed(1d);
        _clipPlayable.SetTime(0d);
        _loopDuration = clip.length > 0.0 ? clip.length : 1.0;
        _clipPlayable.SetDuration(double.PositiveInfinity);
        var output = AnimationPlayableOutput.Create(_graph, "Character", _animator);
        output.SetSourcePlayable(_clipPlayable);
        output.SetWeight(1f);
        _graph.Play();
        _graph.Evaluate(0f);
        ApplyGameRootAnimation(0d);
        var poseProbe = ProbeHumanoidPose(_animator);
        var probeTime = Math.Min(Math.Max(0.25d, _loopDuration * 0.02d), Math.Min(2.0d, _loopDuration));
        _clipPlayable.SetTime(probeTime);
        _graph.Evaluate(0f);
        ApplyGameRootAnimation(probeTime);
        var poseDelta = PoseProbeDelta(poseProbe, ProbeHumanoidPose(_animator));
        _clipPlayable.SetTime(0d);
        _graph.Evaluate(0f);
        ApplyGameRootAnimation(0d);
        var multiProbe = ProbeClipMotionAcrossTimeline(_clipPlayable, _graph, _animator, _loopDuration, out var timelineMaxDelta);
        _clipPlayable.SetTime(0d);
        _graph.Evaluate(0f);
        ApplyGameRootAnimation(0d);
        if (!clip.humanMotion && poseDelta <= 0.00001f && timelineMaxDelta <= 0.00001f)
        {
            StopGraph();
            RestoreGenericPreviewRest(genericRest);
            _animator.enabled = false;
            _currentClip = null; _playingModel = null; _lockPreviewRootTransforms = false;
            ResetGameRootAnimation(); ClearFaceCompanion(); ClearLiveFaceLayer();
            LastPlaybackError = "此片段没有可绑定的身体动作，未应用到角色骨架：" + clip.name;
            Debug.LogWarning("[AnimPlayer] " + LastPlaybackError);
            return;
        }
        else if (clip.humanMotion && timelineMaxDelta <= 0.00001f)
        {
            Debug.LogWarning($"[AnimPlayer] '{clip.name}' has little/no humanoid body motion on this model. " +
                             "This is usually a scene/root/movie-only Live asset or the wrong body clip, not a UI click failure.");
        }
        // Prefer game HumanoidIK only when the scene supplied a real target.
        // There is no generic foot-plant substitute here: the live 019 scene
        // was inspected in the original player and its HumanoidIKTarget array
        // is empty, so adding a guessed solver would diverge from the game.
        var useFootPlant = false;
        if (previewFootStabilizer && clip.humanMotion &&
            !gameHumanoidIKActive && !_gameRootAnimationActive)
            InitializeGameMotionStabilizer(clip, model);
        else
            _gameMotionStabilizerActive = false;

        ConfigureFootPlantIK(model, useFootPlant);
        if (useFootPlant && _clipPlayable.IsValid())
            _clipPlayable.SetApplyPlayableIK(true);
        CharacterLoader.Instance?.WakePhysicsAfterAnimationStart();

        var canDriveHumanoid = !clip.humanMotion ||
            (avatar != null && avatar.isValid && avatar.isHuman);
        _debugUpdateFramesRemaining = 90;
        _debugUpdateFrameCount = 0;
        playSw.Stop();
        Debug.Log($"[AnimPlayer] Play '{clip.name}' graph={(_graph.IsValid() && _graph.IsPlaying())}, length={clip.length:F2}s, " +
                  $"humanMotion={clip.humanMotion}, model='{model.name}', " +
                  $"avatar={(avatar != null ? avatar.name : "<none>")}, canDrive={canDriveHumanoid}, " +
                  $"rootLocked={_lockPreviewRootTransforms}, applyRootMotion={_animator.applyRootMotion}, playerActive={gameObject.activeInHierarchy}, " +
                  $"playerEnabled={enabled}, probeTime={probeTime:F2}, probeDelta={poseDelta:F6}, " +
                  $"multiProbe=[{multiProbe}], maxProbeDelta={timelineMaxDelta:F6}, " +
                  $"directSampleFallback={_directSampleFallback}, lockedAncestors={_previewRootRest.Count} " +
                  $"[{string.Join(", ", _previewRootRest.Keys.Where(t => t != null).Select(t => t.name))}], " +
                  $"requested='{requestedClipName}', " +
                  $"gameRootAnimation={_gameRootAnimationActive}:{(_gameRootAnimationData != null ? _gameRootAnimationData.Source : "<none>")}, " +
                  $"rootTranslation={(_gameRootAnimationPlaybackEnabled || ApplyGameRootTranslationInViewer ? "applied" : "locked")}, " +
                  $"rootRotation={(_gameRootAnimationPlaybackEnabled || ApplyGameRootRotationInViewer ? "applied" : "locked")}, " +
                  $"gameHumanoidIK={_gameHumanoidIKActive}:{(_gameHumanoidIKEvent != null ? _gameHumanoidIKEvent.ActiveTargetPath : "<none>")}, " +
                  $"gameStabilizer={_gameMotionStabilizerActive}, " +
                  $"footPlantIK={(_footPlantIK != null && _footPlantIK.IsConfigured)}, " +
                  $"faceCompanion={_faceCompanionActive}:{(_faceCompanionClip != null ? _faceCompanionClip.name : "<none>")}" +
                  $"{(_faceCompanionActive ? " src=" + _faceCompanionSource : "")}, " +
                  $"liveFace=lip:{_lipSyncActive}/exp:{UsesExpressionEvents}/param:{_faceAnimParamActive}" +
                  $"{(_lipSyncActive ? " lipSrc=" + _lipSyncSource : "")}, " +
                  $"playMs={playSw.ElapsedMilliseconds}");
        // Loading/probing happened before playback began; do not count that
        // work as animation time on the first frame.
        _previewClock.Reset(Time.realtimeSinceStartupAsDouble);
    }

    private AnimationClip LoadClip(AssetBundle ab, string clipName, string sourceBundle = null)
    {
        if (ab == null || string.IsNullOrEmpty(clipName))
            return null;

        var cacheKey = (ab.name ?? "") + "|" + NormalizeClipName(clipName);
        if (_clipCache.TryGetValue(cacheKey, out var cached) && cached != null)
            return cached;

        // Fast path first: precise LoadAsset. LoadAllAssets is expensive and was
        // the main hitch when clicking animation buttons.
        var requestedName = NormalizeClipName(clipName);
        AnimationClip clip = null;

        if (PrismBodyAnimationCatalog.TryLoadAuthoredClip(ab, clipName, out var authored, sourceBundle))
        {
            if (authored != null) _clipCache[cacheKey] = authored;
            return authored;
        }

        try
        {
            clip = ab.LoadAsset<AnimationClip>(clipName);
            if (clip != null) { _clipCache[cacheKey] = clip; return clip; }

            if (!clipName.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            {
                clip = ab.LoadAsset<AnimationClip>(clipName + ".anim");
                if (clip != null) { _clipCache[cacheKey] = clip; return clip; }
            }

            if (!string.IsNullOrEmpty(requestedName) &&
                !requestedName.Equals(clipName, StringComparison.OrdinalIgnoreCase))
            {
                clip = ab.LoadAsset<AnimationClip>(requestedName);
                if (clip != null) { _clipCache[cacheKey] = clip; return clip; }
                clip = ab.LoadAsset<AnimationClip>(requestedName + ".anim");
                if (clip != null) { _clipCache[cacheKey] = clip; return clip; }
            }

            // Path-style names in the index (assets/.../foo.anim)
            foreach (var assetName in ab.GetAllAssetNames())
            {
                if (string.IsNullOrEmpty(assetName)) continue;
                if (!assetName.EndsWith(".anim", StringComparison.OrdinalIgnoreCase) &&
                    !assetName.EndsWith(".playable", StringComparison.OrdinalIgnoreCase))
                    continue;

                var fileName = System.IO.Path.GetFileNameWithoutExtension(assetName);
                if (!fileName.Equals(requestedName, StringComparison.OrdinalIgnoreCase) &&
                    !NormalizeClipName(assetName).Equals(requestedName, StringComparison.OrdinalIgnoreCase))
                    continue;

                clip = ab.LoadAsset<AnimationClip>(assetName);
                if (clip != null) { _clipCache[cacheKey] = clip; return clip; }
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] LoadAsset failed in '{ab.name}': {e.Message}");
        }

        // Sub-asset-only bundles (Timeline recordings): fall back to LoadAllAssets once.
        AnimationClip[] clips;
        try
        {
            clips = ab.LoadAllAssets<AnimationClip>();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Failed to enumerate clips in '{ab.name}': {e.Message}");
            clips = Array.Empty<AnimationClip>();
        }

        clip = clips.FirstOrDefault(c => c != null &&
            NormalizeClipName(c.name).Equals(requestedName, StringComparison.OrdinalIgnoreCase));
        if (clip != null) { _clipCache[cacheKey] = clip; return clip; }

        var available = clips
            .Where(c => c != null)
            .Select(c => c.name)
            .Distinct()
            .Take(40)
            .ToArray();
        Debug.LogWarning($"[AnimPlayer] Requested '{clipName}', bundle clips ({clips.Length}): " +
                         (available.Length > 0 ? string.Join(", ", available) : "<none>"));

        return null;
    }

    private static string NormalizeClipName(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        value = value.Replace('\\', '/');
        var slash = value.LastIndexOf('/');
        if (slash >= 0) value = value.Substring(slash + 1);
        if (value.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            value = value.Substring(0, value.Length - 5);
        return value.Trim();
    }

    private static bool TryResolveLiveBodyAnimation(
        string requestedBundleName,
        string requestedClipName,
        out string bodyBundleName,
        out string bodyClipName,
        out string rootAnimationName)
    {
        bodyBundleName = requestedBundleName;
        bodyClipName = requestedClipName;
        rootAnimationName = requestedClipName;
        // Do not replace 019_FuySOS with 005_STWing here. The Live list entry
        // is already the body motion the user selected; swapping it makes the
        // preview show the wrong dance even when root locking is correct.
        return false;
    }

    public void Stop()
    {
        CancelPreviewSelection();
        StopStandaloneLip();
        LastPlaybackError = null;
        EndExternalBakeCapture();
        if (_footPlantIK != null)
            _footPlantIK.DisablePlanting();
        _footPlantIK = null;
        if (_gameHumanoidIKEvent != null)
            _gameHumanoidIKEvent.DisablePreview();
        _gameHumanoidIKEvent = null;
        _gameHumanoidIKActive = false;
        StopGraph();
        RestorePlaybackPlacement();
        _playingModel = null;
        _directSampleFallback = false;
        _gameMotionStabilizerActive = false;
        ResetGameRootAnimation();
        ClearFaceCompanion();
        ClearLiveFaceLayer();
        _supportFoot = SupportFoot.None;
        _sampleTime = 0d;
        if (_animation != null)
            _animation.Stop();
    }

    private void StopGraph()
    {
        _boundedPreviewOwner = -1;
        _boundedPreviewPaused = false;
        _boundedPreviewTime = null;
        _boundedSeek = null;
        if (_graph.IsValid())
            _graph.Destroy();
    }

    void Update()
    {
        var currentModel = CharacterLoader.Instance != null ? CharacterLoader.Instance.CurrentModel : null;
        if (_playingModel != null && currentModel != null && _playingModel != currentModel)
        {
            Stop();
            return;
        }
        // Animator's native update has completed by this point, while Magica's
        // BeforeLateUpdate callback has not yet consumed the body pose. Apply
        // the requested external sample here so both systems see the same pose.
        if (_externalBakeCapture)
        {
            // Realtime export mode advances the same playable from this
            // Update callback, before Magica consumes the pose in its normal
            // PlayerLoop callbacks. This preserves Unity preview ordering
            // without manually invoking the physics delegates.
            if (_externalBakeRealtime)
                _sampleTime = Math.Min(_loopDuration, _sampleTime + _externalBakeStep);
            ApplyExternalBakeGraph();
            if (_externalBakeRealtime)
                SnapshotExternalBakeBodyPose();
        }
    }

    int _previewBodySampleFrame = -1;

    internal void EvaluatePreviewBodyBeforePhysics()
    {
        if (_previewBodySampleFrame == Time.frameCount) return;
        _previewBodySampleFrame = Time.frameCount;
        if (CharacterLoader.Instance?.MvRecorder?.IsHoldingSimulation == true && !_boundedSeek.HasValue) return;
        if (_liveFrameBakeCapture)
        {
            // Advance the preview at a deterministic step from the same
            // pre-physics phase used during ordinary playback. Both Spring
            // and Magica then consume this exact pose without another tick.
            _sampleTime = Math.Min(_loopDuration, _sampleTime + _liveFrameBakeStep);
            ApplyExternalBakeGraph();
        }
        else if (!_externalBakeCapture)
        {
            if (_directSampleFallback)
                TickDirectSampleFallback();
            else
                TickPlayableGraph();
        }

        RestorePreviewRootTransforms();
        ApplyGameRootAnimation(GetCurrentPreviewTime());
        ApplyFaceRigFollowers();
        ApplyGameMotionStabilizer();
    }

    void LateUpdate()
    {
        // Defensive fallback if another integration replaced the entire loop.
        // The ordinary installed path has already sampled before physics.
        if (_previewBodySampleFrame != Time.frameCount)
            EvaluatePreviewBodyBeforePhysics();
        EvaluatePreviewFace(GetCurrentPreviewTime());
    }

    void EvaluatePreviewFace(double previewTime)
    {
        // Body Head pose is final for this frame — glue face FBX before sampling
        // companion / writing FaceAnimation params (blink / mouth / eyes).
        ApplyFaceRigFollowers();
        ApplyFaceCompanion(previewTime);
        ApplyLiveFaceLayer(previewTime);
        ApplyStandaloneLip();
        // Companion SampleAnimation + LipSync may leave FaceAnimation one step
        // stale; force a final param pass after follower so blink/eyes show.
        FinalizeFaceAnimationPose();
    }

    private void ApplyExternalBakeGraph()
    {
        if (_directSampleFallback)
        {
            _currentClip?.SampleAnimation(_playingModel, (float)_sampleTime);
            RestorePreviewRootTransforms();
        }
        else if (_graph.IsValid() && _clipPlayable.IsValid())
        {
            _clipPlayable.SetTime(_sampleTime);
            _graph.Evaluate(0f);
        }
        ApplyGameRootAnimation(_sampleTime);
    }

    /// <summary>
    /// Put the live preview into deterministic external-sampling mode. The
    /// exporter calls EvaluateExternalBakeSample before yielding to the end of
    /// the frame; LateUpdate then leaves the sampled body pose alone while the
    /// real Magica PlayerLoop updates the live cloth and hair.
    /// </summary>
    public bool BeginExternalBakeCapture(GameObject model)
    {
        if (model == null || _playingModel != model || _currentClip == null)
            return false;
        if (!_directSampleFallback && (!_graph.IsValid() || !_clipPlayable.IsValid()))
            return false;

        _externalBakeRealtime = false;
        _externalBakeStep = 1f / 30f;
        _externalBakeAnimator = _animator;
        _externalBakePreviousController = _animator != null
            ? _animator.runtimeAnimatorController
            : null;
        // An Animator controller still ticks during the yielded bake and can
        // overwrite the externally evaluated Playable with its default pose.
        // The live preview itself is Playable-driven, so keep that controller
        // out of the way until EndExternalBakeCapture restores it.
        if (_externalBakeAnimator != null)
            _externalBakeAnimator.runtimeAnimatorController = null;
        _externalBakeCapture = true;
        _externalBakeBodyTransforms.Clear();
        _externalBakeBodyPose.Clear();
        if (_playingModel != null)
            _externalBakeBodyTransforms.AddRange(_playingModel.GetComponentsInChildren<Transform>(true));
        _sampleTime = 0d;
        _supportFoot = SupportFoot.None;
        if (_leftFoot != null && _rightFoot != null)
        {
            _leftFootPrevious = _leftFoot.position;
            _rightFootPrevious = _rightFoot.position;
            _previewGroundY = Mathf.Min(_leftFootPrevious.y, _rightFootPrevious.y);
        }
        if (_directSampleFallback)
        {
            _currentClip.SampleAnimation(_playingModel, 0f);
            RestorePreviewRootTransforms();
            ApplyGameRootAnimation(0d);
        }
        else
        {
            _clipPlayable.SetTime(0d);
            _graph.Evaluate(0f);
            ApplyGameRootAnimation(0d);
        }
        return true;
    }

    /// <summary>
    /// Save the animation-driven body pose for the current external sample.
    /// Secondary bones are intentionally excluded so their post-physics values
    /// remain untouched when the native Animator restores its controller pose.
    /// </summary>
    public void SnapshotExternalBakeBodyPose()
    {
        _externalBakeBodyPose.Clear();
        for (var i = 0; i < _externalBakeBodyTransforms.Count; i++)
        {
            var t = _externalBakeBodyTransforms[i];
            if (t == null || IsExternalBakeSecondaryBone(t.name))
                continue;
            _externalBakeBodyPose[t] = (t.localPosition, t.localRotation, t.localScale);
        }
    }

    /// <summary>Restore the body pose saved during AnimationPlayer.Update.</summary>
    public void RestoreExternalBakeBodyPose()
    {
        foreach (var pair in _externalBakeBodyPose)
        {
            if (pair.Key == null) continue;
            pair.Key.localPosition = pair.Value.position;
            pair.Key.localRotation = pair.Value.rotation;
            pair.Key.localScale = pair.Value.scale;
        }
    }

    private static bool IsExternalBakeSecondaryBone(string name)
    {
        if (string.IsNullOrEmpty(name)) return false;
        return name.StartsWith("HAIR_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Skirt_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("acce_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Ribbon_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Streamer_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("SStreamer_", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("Lace_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Start external capture while retaining the ordinary Unity frame loop.
    /// The playable is advanced by exactly one fixed step from Update before
    /// Magica's normal callbacks run, so the sampled pose matches preview.
    /// </summary>
    public bool BeginExternalRealtimeBakeCapture(GameObject model, float step)
    {
        if (!BeginExternalBakeCapture(model))
            return false;
        _externalBakeRealtime = true;
        _externalBakeStep = Mathf.Clamp(step, 1f / 120f, 1f / 10f);
        return true;
    }

    /// <summary>
    /// Run deterministic frame-by-frame playback from the normal LateUpdate
    /// point so the real Magica PlayerLoop can solve afterward. The exporter
    /// only reads the finished transforms at end-of-frame.
    /// </summary>
    public bool BeginLiveFrameBakeCapture(GameObject model, float step)
    {
        if (!BeginExternalBakeCapture(model))
            return false;
        _externalBakeCapture = false;
        _externalBakeRealtime = false;
        _liveFrameBakeCapture = true;
        _liveFrameBakeStep = Mathf.Clamp(step, 1f / 120f, 1f / 10f);
        // The exporter reads frame zero before the first end-of-frame tick.
        EvaluatePreviewFace(0d);
        return true;
    }

    /// <summary>
    /// Restart the live preview at frame zero and let its ordinary manual
    /// PlayableGraph evaluation run once per Unity frame.  Unlike the older
    /// bake modes this does not SetTime/Evaluate(0) on every sample and does
    /// not detach the Animator controller, so animation, game IK and Magica
    /// see the same update order as the visible viewer preview.
    /// </summary>
    public bool BeginNaturalPreviewBakeCapture(GameObject model, float step)
    {
        if (model == null || _playingModel != model || _currentClip == null)
            return false;
        if (!_directSampleFallback && (!_graph.IsValid() || !_clipPlayable.IsValid()))
            return false;

        EndExternalBakeCapture();
        _naturalPreviewBakeCapture = true;
        // A positive step is useful for deterministic offline capture.  Zero
        // deliberately follows the unscaled realtime clock, like ordinary
        // viewer playback; some physics packages use the real PlayerLoop time
        // and become unstable when Unity's capture clock runs unthrottled.
        _naturalPreviewBakeStep = step > 0f
            ? Mathf.Clamp(step, 1f / 120f, 1f / 10f)
            : 0f;
        _sampleTime = 0d;
        _supportFoot = SupportFoot.None;
        if (_leftFoot != null && _rightFoot != null)
        {
            _leftFootPrevious = _leftFoot.position;
            _rightFootPrevious = _rightFoot.position;
            _previewGroundY = Mathf.Min(_leftFootPrevious.y, _rightFootPrevious.y);
        }

        if (_directSampleFallback)
        {
            _currentClip.SampleAnimation(_playingModel, 0f);
            RestorePreviewRootTransforms();
            ApplyGameRootAnimation(0d);
        }
        else
        {
            _clipPlayable.SetTime(0d);
            _graph.Evaluate(0f);
            ApplyGameRootAnimation(0d);
        }
        return true;
    }

    /// <summary>
    /// Evaluate the live preview body at a fixed time while external bake mode
    /// is active. Physics is intentionally not advanced here; yielding to
    /// WaitForEndOfFrame lets Unity run the ordinary LateUpdate/Magica order.
    /// </summary>
    public bool EvaluateExternalBakeSample(float time)
    {
        if (!_externalBakeCapture || _currentClip == null || _playingModel == null)
            return false;
        var sample = Mathf.Clamp(time, 0f, Mathf.Max(0f, _currentClip.length));
        _sampleTime = sample;
        if (_directSampleFallback)
        {
            _currentClip.SampleAnimation(_playingModel, sample);
            RestorePreviewRootTransforms();
            ApplyGameRootAnimation(sample);
        }
        else
        {
            _clipPlayable.SetTime(sample);
            _graph.Evaluate(0f);
            ApplyGameRootAnimation(sample);
        }
        // Same order as LateUpdate preview: body pose first, then glue the
        // dual-Head face rig so export samples match the on-screen face.
        ApplyFaceRigFollowers();
        return true;
    }

    public void EndExternalBakeCapture()
    {
        if (_externalBakeAnimator != null)
        {
            _externalBakeAnimator.runtimeAnimatorController = _externalBakePreviousController;
            _externalBakeAnimator = null;
            _externalBakePreviousController = null;
        }
        _externalBakeCapture = false;
        _externalBakeRealtime = false;
        _externalBakeStep = 1f / 30f;
        _liveFrameBakeCapture = false;
        _liveFrameBakeStep = 1f / 30f;
        _naturalPreviewBakeCapture = false;
        _naturalPreviewBakeStep = 1f / 60f;
        _externalBakeBodyTransforms.Clear();
        _externalBakeBodyPose.Clear();
        // Export duration is not elapsed preview time when preview resumes.
        _previewClock.Reset(Time.realtimeSinceStartupAsDouble);
    }

    private static void ApplyFaceRigFollowers()
    {
        var model = CharacterLoader.Instance != null
            ? CharacterLoader.Instance.CurrentModel
            : null;
        if (model == null)
            return;
        var followers = model.GetComponentsInChildren<PrismFaceRigFollower>(true);
        for (var i = 0; i < followers.Length; i++)
        {
            if (followers[i] != null && followers[i].enabled)
                followers[i].ApplyNow();
        }
        CharacterLoader.Instance?.ApplyCostumeFacePaintPose();
    }

    private static void FinalizeFaceAnimationPose()
    {
        var facial = FindFacialController();
        // Re-compose blink/mouth onto FaceAnimation after body + follower.
        if (facial != null) facial.ApplyNow();
        CharacterLoader.Instance?.ApplyCostumeFacePaintPose();
    }

    private void TickPlayableGraph()
    {
        if (!_graph.IsValid() || !_clipPlayable.IsValid() || _loopDuration <= 0.0) return;

        if (_boundedSeek is { } seek)
        {
            _boundedSeek = null;
            CharacterLoader.Instance?.ApplyLivePerformerVisibility(_playingModel, seek.time);
            if (seek.sampleAnchor != null)
            {
                SampleBoundedPose(seek.anchor);
                seek.sampleAnchor();
            }
            _clipPlayable.SetTime(seek.time);
            _graph.Evaluate(0f);
            _previewClock.Reset(Time.realtimeSinceStartupAsDouble);
            return; // The ordinary pre-physics phase applies the destination root.
        }
        if (_boundedPreviewPaused) return;

        var deltaTime = _boundedPreviewTime != null
            ? (float)Math.Max(0d, _boundedPreviewTime() - _clipPlayable.GetTime())
            : _previewClock.Step(Time.realtimeSinceStartupAsDouble, _naturalPreviewBakeCapture, _naturalPreviewBakeStep);
        if (_boundedPreviewOwner != -1)
        {
            var currentTime = _clipPlayable.GetTime();
            deltaTime = (float)Math.Min(deltaTime, Math.Max(0d, _boundedPreviewEnd - currentTime));
            CharacterLoader.Instance?.ApplyLivePerformerVisibility(_playingModel, currentTime + deltaTime);
        }
        _graph.Evaluate(deltaTime);
        if (_debugUpdateFramesRemaining > 0)
        {
            _debugUpdateFramesRemaining--;
            _debugUpdateFrameCount++;
            if (_debugUpdateFrameCount == 1 || _debugUpdateFrameCount == 30 || _debugUpdateFrameCount == 90)
                Debug.Log($"[AnimPlayer] Update tick frame={_debugUpdateFrameCount}, time={_clipPlayable.GetTime():F3}, " +
                          $"graphPlaying={_graph.IsPlaying()}, animatorEnabled={(_animator != null && _animator.enabled)}");
        }

        var time = _clipPlayable.GetTime();
        if (_boundedPreviewOwner != -1 && _boundedPreviewEnd - time < .000001d && time != _boundedPreviewEnd)
        {
            _clipPlayable.SetTime(_boundedPreviewEnd);
            _graph.Evaluate(0f);
            time = _boundedPreviewEnd;
        }
        if (time >= _loopDuration)
        {
            _clipPlayable.SetTime(_naturalPreviewBakeCapture
                ? _loopDuration
                : time % _loopDuration);
            _graph.Evaluate(0f);
            time = _clipPlayable.GetTime();
        }
        ApplyGameRootAnimation(time);
    }

    internal void SampleBoundedPreviewFrames(int owner, int first, int count, Action<int> capture)
    {
        if (!TryReadBoundedPreview(owner, out var time))
            throw new InvalidOperationException("无法在准备跟拍时读取角色动作");
        try
        {
            for (var frame = first; frame < first + count; frame++)
            {
                SampleBoundedPose(frame / (double)PrismSosOpeningMotion.FrameRate);
                capture(frame);
            }
        }
        finally { SampleBoundedPose(time); }
    }

    private void SampleBoundedPose(double time)
    {
        _clipPlayable.SetTime(time);
        _graph.Evaluate(0f);
        RestorePreviewRootTransforms();
        ApplyGameRootAnimation(time);
    }

    private void TickDirectSampleFallback()
    {
        if (_currentClip == null || _playingModel == null || _loopDuration <= 0.0)
            return;

        var currentModel = CharacterLoader.Instance != null ? CharacterLoader.Instance.CurrentModel : null;
        if (currentModel != null && _playingModel != currentModel)
        {
            Stop();
            return;
        }

        var deltaTime = _previewClock.Step(Time.realtimeSinceStartupAsDouble,
            _naturalPreviewBakeCapture, _naturalPreviewBakeStep);
        _sampleTime += deltaTime;
        if (_sampleTime >= _loopDuration)
            _sampleTime = _naturalPreviewBakeCapture
                ? _loopDuration
                : _sampleTime % _loopDuration;

        _currentClip.SampleAnimation(_playingModel, (float)_sampleTime);
        RestorePreviewRootTransforms();
        ApplyGameRootAnimation(_sampleTime);

        if (_debugUpdateFramesRemaining > 0)
        {
            _debugUpdateFramesRemaining--;
            _debugUpdateFrameCount++;
            if (_debugUpdateFrameCount == 1 || _debugUpdateFrameCount == 30 || _debugUpdateFrameCount == 90)
                Debug.Log($"[AnimPlayer] DirectSample tick frame={_debugUpdateFrameCount}, time={_sampleTime:F3}, " +
                          $"clip='{_currentClip.name}'");
        }
    }

    private void RestorePreviewRootTransforms()
    {
        if (!_lockPreviewRootTransforms || _previewHips == null) return;

        // Scene/Timeline clips can contain absolute curves for CharacterModel,
        // Body and the prefab's "root" node.  Those are staging coordinates, not
        // pose data.  Keep every ancestor above Hips at its preview rest transform.
        foreach (var pair in _previewRootRest)
        {
            if (pair.Key == null) continue;
            pair.Key.localPosition = pair.Value.position;
            pair.Key.localRotation = pair.Value.rotation;
            pair.Key.localScale = pair.Value.scale;
        }

        // Do not pin Hips translation during preview.  Live/dance humanoid
        // clips often carry pelvis motion that works together with Unity's
        // FootIK pass; forcing Hips back to the bind local position makes the
        // feet look like they are sliding in place.  We only keep its scale
        // stable so imported clips cannot distort the character.
        _previewHips.localScale = _previewHipsLocalScale;
    }

    private void RestorePlaybackPlacement()
    {
        RestorePreviewRootTransforms();
        // RootAnimation owns a local setup transform independently of the
        // Humanoid ancestor lock. Undo its last sample before the next clip
        // records Setup, including when the next clip has no root companion.
        if (_gameRootAnimationActive && _gameRootAnimationTarget != null)
        {
            _gameRootAnimationTarget.localPosition = _gameRootAnimationStartPosition;
            _gameRootAnimationTarget.localRotation = _gameRootAnimationStartRotation;
        }
        _lockPreviewRootTransforms = false;
        _previewRootRest.Clear();
        _previewHips = null;
    }

    private double GetCurrentPreviewTime()
    {
        if (_directSampleFallback)
            return _sampleTime;
        if (_clipPlayable.IsValid())
            return _clipPlayable.GetTime();
        return 0d;
    }

    private void ResetGameRootAnimation()
    {
        _gameRootAnimationActive = false;
        _gameRootAnimationPlaybackEnabled = false;
        _gameRootAnimationTarget = null;
        _gameRootAnimationData = null;
        _gameRootAnimationLookupName = null;
        _gameRootAnimationStartPosition = Vector3.zero;
        _gameRootAnimationStartRotation = Quaternion.identity;
        _gameRootAnimationInitialPosition = Vector3.zero;
        _gameRootAnimationInitialRotation = Quaternion.identity;
        _gameRootAnimationScale = 1f;
    }

    private void ClearFaceCompanion()
    {
        if (_faceCompanionActive)
        {
            PrismFacialController facial = null;
            var model = CharacterLoader.Instance != null
                ? CharacterLoader.Instance.CurrentModel
                : null;
            if (model != null)
            {
                facial = model.GetComponent<PrismFacialController>() ??
                         model.GetComponentInChildren<PrismFacialController>(true);
            }
            facial?.EndClipDrivenExpression();
        }

        _faceCompanionClip = null;
        _faceCompanionSource = null;
        _faceSampleRoot = null;
        _faceCompanionActive = false;
    }

    private void ClearLipSync()
    {
        if (_lipSyncActive)
        {
            var facial = FindFacialController();
            facial?.EndMouthDrivenExpression();
        }

        _lipSyncTable = null;
        _lipSyncSource = null;
        _lipSyncActive = false;
    }

    private void ClearLiveFaceLayer()
    {
        // Tear down without intermediate ownership thrash.
        if (_lipSyncActive)
        {
            var facial = FindFacialController();
            facial?.EndMouthDrivenExpression();
        }
        _lipSyncTable = null;
        _lipSyncSource = null;
        _lipSyncActive = false;

        _expressionEventData = null;
        _expressionEventSource = null;
        _expressionEventActive = false;
        _sosExpressions = null;
        _expressionEvents.Clear();
        _expressionLastEyelidIndex = -1;
        _expressionLastBrowIndex = -1;
        _expressionLastGazeIndex = -1;
        _expressionLastMouthIndex = -1;

        _faceAnimParamCurve = null;
        _faceAnimParamSource = null;
        _faceAnimParamActive = false;

        if (_liveFullFaceActive)
        {
            FindFacialController()?.EndFullParamDrivenExpression();
            _liveFullFaceActive = false;
        }
    }

    private void ClearExpressionEvents()
    {
        _expressionEventData = null;
        _expressionEventSource = null;
        _expressionEventActive = false;
        _sosExpressions = null;
        _expressionEvents.Clear();
        _expressionLastEyelidIndex = -1;
        _expressionLastBrowIndex = -1;
        _expressionLastGazeIndex = -1;
        _expressionLastMouthIndex = -1;
        RefreshLiveFaceOwnership();
    }

    private void ClearFaceAnimParam()
    {
        _faceAnimParamCurve = null;
        _faceAnimParamSource = null;
        _faceAnimParamActive = false;
        RefreshLiveFaceOwnership();
    }

    private void RefreshLiveFaceOwnership()
    {
        var facial = FindFacialController();
        if (facial == null)
            return;

        var wantFull = UsesExpressionEvents || _faceAnimParamActive;
        if (wantFull && !_liveFullFaceActive)
        {
            // Event timeline owns eye/brow; keep auto-blink only when no events.
            facial.BeginFullParamDrivenExpression(keepAutoBlink: !UsesExpressionEvents);
            _liveFullFaceActive = true;
        }
        else if (!wantFull && _liveFullFaceActive)
        {
            facial.EndFullParamDrivenExpression();
            _liveFullFaceActive = false;
            if (_lipSyncActive)
                facial.BeginMouthDrivenExpression();
        }
    }

    private static PrismFacialController FindFacialController()
    {
        var model = CharacterLoader.Instance != null
            ? CharacterLoader.Instance.CurrentModel
            : null;
        if (model == null)
            return null;
        return model.GetComponent<PrismFacialController>() ??
               model.GetComponentInChildren<PrismFacialController>(true);
    }

    private void ConfigureFaceCompanion(
        AnimationClip bodyClip,
        string requestedClipName,
        string rootAnimationLookupName)
    {
        ClearFaceCompanion();
        // Mutual exclusion: bone companion and Live face layer do not stack.
        ClearLiveFaceLayer();

        var loader = CharacterLoader.Instance;
        var head = loader != null ? loader.CurrentHead : null;
        if (head == null || bodyClip == null)
            return;

        var keys = EnumerateFaceCompanionKeys(
            bodyClip.name, requestedClipName, rootAnimationLookupName);
        if (keys.Count == 0)
            return;

        EnsureFaceCompanionIndex();

        string bundleName = null;
        string faceClipName = null;
        string matchedKey = null;
        foreach (var key in keys)
        {
            if (_faceCompanionLookupCache.TryGetValue(key, out var cached))
            {
                if (string.IsNullOrEmpty(cached.bundleName))
                    continue;
                bundleName = cached.bundleName;
                faceClipName = cached.clipName;
                matchedKey = key;
                break;
            }

            if (_faceCompanionIndex != null &&
                _faceCompanionIndex.TryGetValue(key, out var hit))
            {
                _faceCompanionLookupCache[key] = hit;
                bundleName = hit.bundleName;
                faceClipName = hit.clipName;
                matchedKey = key;
                break;
            }

            _faceCompanionLookupCache[key] = default;
        }

        if (string.IsNullOrEmpty(bundleName) || string.IsNullOrEmpty(faceClipName))
        {
            Debug.Log(
                $"[AnimPlayer] No face companion for body='{bodyClip.name}' " +
                $"(tried: {string.Join(", ", keys)})");
            return;
        }

        var ab = BundleManager.Instance != null
            ? (BundleManager.Instance.LoadOnly(bundleName) ??
               BundleManager.Instance.LoadWithDeps(bundleName))
            : null;
        if (ab == null)
        {
            Debug.LogWarning($"[AnimPlayer] Face companion bundle missing: {bundleName}");
            return;
        }

        var faceClip = LoadClip(ab, faceClipName);
        if (faceClip == null)
        {
            Debug.LogWarning(
                $"[AnimPlayer] Face companion clip missing: '{faceClipName}' in {bundleName}");
            return;
        }

        _faceCompanionClip = faceClip;
        _faceCompanionSource = $"{faceClip.name}/{bundleName} (key={matchedKey})";
        _faceSampleRoot = ResolveFaceSampleRoot(head);
        _faceCompanionActive = _faceSampleRoot != null;
        if (!_faceCompanionActive)
        {
            Debug.LogWarning("[AnimPlayer] Face companion found but no head sample root");
            ClearFaceCompanion();
            return;
        }

        var facial = loader.CurrentModel != null
            ? loader.CurrentModel.GetComponent<PrismFacialController>()
            : null;
        if (facial == null && loader.CurrentModel != null)
            facial = loader.CurrentModel.GetComponentInChildren<PrismFacialController>(true);
        facial?.BeginClipDrivenExpression();

        // Seed frame 0 so expression is visible immediately, not only after LateUpdate.
        ApplyFaceCompanion(0d);
        Debug.Log(
            $"[AnimPlayer] Face companion loaded: body='{bodyClip.name}', " +
            $"face='{faceClip.name}', len={faceClip.length:F2}s, " +
            $"humanMotion={faceClip.humanMotion}, sampleRoot='{_faceSampleRoot.name}', " +
            $"src={_faceCompanionSource}");
    }

    private void ApplyFaceCompanion(double time)
    {
        if (!_faceCompanionActive ||
            _faceCompanionClip == null ||
            _faceSampleRoot == null)
            return;

        // Companion face tracks are authored against the same timeline as the
        // body clip when lengths match; otherwise loop the face clip.
        var faceLen = _faceCompanionClip.length > 0f ? _faceCompanionClip.length : 1f;
        float t;
        if (_loopDuration > 0.0 &&
            Mathf.Abs((float)_loopDuration - faceLen) < 0.05f)
        {
            t = (float)(time % _loopDuration);
            if (t < 0f) t += (float)_loopDuration;
        }
        else
        {
            t = (float)(time % faceLen);
            if (t < 0f) t += faceLen;
        }

        _faceCompanionClip.SampleAnimation(_faceSampleRoot, t);
    }

    private static GameObject ResolveFaceSampleRoot(GameObject headRoot)
    {
        if (headRoot == null)
            return null;

        // Authored face clips bind under the head FBX root (e.g. M_Head_18_fbx)
        // or face_boneGp. Prefer the transform that owns the FaceAnimation
        // Animator, then fall back to common path roots.
        var faceAnimator = headRoot.GetComponentsInChildren<Animator>(true)
            .FirstOrDefault(a =>
                a != null &&
                a.runtimeAnimatorController != null &&
                a.runtimeAnimatorController.name.IndexOf(
                    "FaceAnimation", StringComparison.OrdinalIgnoreCase) >= 0);
        if (faceAnimator != null)
            return faceAnimator.gameObject;

        foreach (var t in headRoot.GetComponentsInChildren<Transform>(true))
        {
            if (t == null || string.IsNullOrEmpty(t.name)) continue;
            if (t.name.IndexOf("face_boneGp", StringComparison.OrdinalIgnoreCase) >= 0)
                return t.gameObject;
        }

        foreach (var t in headRoot.GetComponentsInChildren<Transform>(true))
        {
            if (t == null || string.IsNullOrEmpty(t.name)) continue;
            if (t.name.EndsWith("_fbx", StringComparison.OrdinalIgnoreCase) ||
                t.name.IndexOf("_Head_", StringComparison.OrdinalIgnoreCase) >= 0)
                return t.gameObject;
        }

        return headRoot;
    }

    private static List<string> EnumerateFaceCompanionKeys(
        string bodyClipName,
        string requestedClipName,
        string rootAnimationLookupName)
    {
        var keys = new List<string>();
        void add(string raw)
        {
            var n = NormalizeCompanionStem(raw);
            if (string.IsNullOrEmpty(n)) return;
            if (!keys.Contains(n))
                keys.Add(n);
            // DressO body assets often keep ".anim" in the AnimationClip name.
            var noAnim = n.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)
                ? n.Substring(0, n.Length - 5)
                : n;
            if (!string.IsNullOrEmpty(noAnim) && !keys.Contains(noAnim))
                keys.Add(noAnim);
        }

        add(bodyClipName);
        add(requestedClipName);
        add(rootAnimationLookupName);
        return keys;
    }

    private static string NormalizeCompanionStem(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        value = value.Replace('\\', '/');
        var slash = value.LastIndexOf('/');
        if (slash >= 0)
            value = value.Substring(slash + 1);
        value = value.Trim();
        // Strip trailing container extension only for path-like names; keep
        // clip names that literally include ".anim" until companion lookup.
        if (value.EndsWith(".playable", StringComparison.OrdinalIgnoreCase))
            value = value.Substring(0, value.Length - 9);
        return value.ToLowerInvariant();
    }

    private void EnsureFaceCompanionIndex()
    {
        if (_faceCompanionIndex != null)
            return;

        _faceCompanionIndex =
            new Dictionary<string, (string bundleName, string clipName)>(
                StringComparer.OrdinalIgnoreCase);

        var database = CharacterDatabase.Instance;
        if (database?.AllEntries == null)
            return;

        foreach (var entry in database.AllEntries)
        {
            if (entry?.assets == null || string.IsNullOrEmpty(entry.BundleName))
                continue;

            foreach (var asset in entry.assets)
            {
                if (asset == null ||
                    !string.Equals(asset.type, "AnimationClip", StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(asset.name))
                    continue;

                var name = asset.name;
                var lower = name.ToLowerInvariant();
                string bodyStem = null;

                if (lower.EndsWith("_exp"))
                    bodyStem = name.Substring(0, name.Length - 4);
                else if (lower.EndsWith("_exp.anim"))
                    bodyStem = name.Substring(0, name.Length - 9);
                else if (lower.EndsWith("_facial"))
                    bodyStem = name.Substring(0, name.Length - 7);
                else if (lower.EndsWith("_facial.anim"))
                    bodyStem = name.Substring(0, name.Length - 12);
                else
                    continue;

                var stemKey = NormalizeCompanionStem(bodyStem);
                if (string.IsNullOrEmpty(stemKey))
                    continue;

                // First registration wins; duplicates are rare for companions.
                if (!_faceCompanionIndex.ContainsKey(stemKey))
                    _faceCompanionIndex[stemKey] = (entry.BundleName, name);

                var stemNoAnim = stemKey.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)
                    ? stemKey.Substring(0, stemKey.Length - 5)
                    : stemKey;
                if (!string.IsNullOrEmpty(stemNoAnim) &&
                    !_faceCompanionIndex.ContainsKey(stemNoAnim))
                    _faceCompanionIndex[stemNoAnim] = (entry.BundleName, name);
            }

            // Container path fallback: 900_dresso_05_cute_00_walk_exp.anim
            if (entry.containers == null)
                continue;
            foreach (var container in entry.containers)
            {
                if (string.IsNullOrEmpty(container))
                    continue;
                var file = container.Replace('\\', '/');
                var slash = file.LastIndexOf('/');
                if (slash >= 0)
                    file = file.Substring(slash + 1);
                var lower = file.ToLowerInvariant();
                if (!lower.EndsWith(".anim"))
                    continue;
                string bodyStem = null;
                if (lower.EndsWith("_exp.anim"))
                    bodyStem = file.Substring(0, file.Length - 9);
                else if (lower.EndsWith("_facial.anim"))
                    bodyStem = file.Substring(0, file.Length - 12);
                else
                    continue;

                var stemKey = NormalizeCompanionStem(bodyStem);
                if (string.IsNullOrEmpty(stemKey) || _faceCompanionIndex.ContainsKey(stemKey))
                    continue;

                // Resolve clip name from assets if present.
                var clipName = entry.assets
                    .FirstOrDefault(a =>
                        a != null &&
                        string.Equals(a.type, "AnimationClip", StringComparison.Ordinal) &&
                        !string.IsNullOrEmpty(a.name))
                    ?.name;
                if (string.IsNullOrEmpty(clipName))
                    clipName = bodyStem + (lower.EndsWith("_exp.anim") ? "_Exp" : "_facial");
                _faceCompanionIndex[stemKey] = (entry.BundleName, clipName);
            }
        }

        Debug.Log($"[AnimPlayer] Face companion index built: {_faceCompanionIndex.Count} keys");
    }

    private void ConfigureLiveFaceLayer(
        AnimationClip bodyClip,
        string requestedClipName,
        string rootAnimationLookupName,
        PrismSosExpressions sosExpressions,
        PRISM.LipSyncTable liveLip,
        PrismLiveCatalog.LipSource lipSource)
    {
        ClearLiveFaceLayer();
        if (bodyClip == null)
            return;

        // Order: ExpressionEvent / FaceAnimParam (if present) then LipSync mouth.
        if (sosExpressions != null)
        {
            _sosExpressions = sosExpressions;
            RefreshLiveFaceOwnership();
            Debug.Log($"[AnimPlayer] Loaded {sosExpressions.Count} eyelid and {sosExpressions.BrowCount} brow events from {PrismSosExpressions.ResourceKey}");
        }
        else
            ConfigureExpressionEvents(bodyClip, requestedClipName, rootAnimationLookupName);
        ConfigureFaceAnimParam(bodyClip, requestedClipName, rootAnimationLookupName);
        if (liveLip != null)
            BindLipSync(bodyClip, liveLip, lipSource.address);
        else
            ConfigureLipSync(bodyClip, requestedClipName, rootAnimationLookupName);

        if (!_lipSyncActive && !UsesExpressionEvents && !_faceAnimParamActive)
        {
            Debug.Log(
                $"[AnimPlayer] Live face layer empty for body='{bodyClip.name}' " +
                "(no LipSync / ExpressionEvent / FaceAnimParam)");
            return;
        }

        Debug.Log(
            $"[AnimPlayer] Live face layer: body='{bodyClip.name}', " +
            $"lip={_lipSyncActive}, expEvents={UsesExpressionEvents}({_sosExpressions?.Count ?? _expressionEvents.Count}), " +
            $"animParam={_faceAnimParamActive}, fullFace={_liveFullFaceActive}");
    }

    private void ApplyLiveFaceLayer(double time)
    {
        if (_faceCompanionActive)
            return;
        ApplyExpressionEvents(time);
        ApplyFaceAnimParam(time);
        ApplySosExpressions(time);
        ApplyLipSync(time);
    }

    private void ApplySosExpressions(double time)
    {
        if (_sosExpressions == null)
            return;
        var (brows, addition) = _sosExpressions.EvaluateBrows(time);
        FindFacialController()?.ApplyDrivenEyesAndBrows(_sosExpressions.Evaluate(time), brows, addition);
    }

    private void ConfigureLipSync(
        AnimationClip bodyClip,
        string requestedClipName,
        string rootAnimationLookupName)
    {
        ClearLipSync();
        if (bodyClip == null)
            return;

        var keys = EnumerateLipSyncKeys(bodyClip.name, requestedClipName, rootAnimationLookupName);
        if (keys.Count == 0)
            return;

        PRISM.LipSyncTable table = null;
        string source = null;
        string matchedKey = null;
        string bundleName = null;
        string assetName = null;

        // 1) Prefer StreamingAssets JSON first (AB MonoBehaviour almost never type-maps).
        //    Avoids multi-key catalog scans + scene-bundle LoadAllAssets freezes.
        foreach (var key in keys)
        {
            table = LoadLipSyncTableFromJson(key);
            if (!IsUsableLipSyncTable(table))
                continue;
            source = $"{table.name} (json key={key})";
            matchedKey = key;
            break;
        }

        // 2) Catalog + typed AB only if JSON missing.
        if (!IsUsableLipSyncTable(table))
        {
            foreach (var key in keys)
            {
                if (_lipSyncLookupCache.TryGetValue(key, out var cached))
                {
                    if (string.IsNullOrEmpty(cached.bundleName))
                        continue;
                    bundleName = cached.bundleName;
                    assetName = cached.assetName;
                    matchedKey = key;
                    break;
                }

                if (TryFindLipSyncEntry(key, out var hit))
                {
                    _lipSyncLookupCache[key] = hit;
                    bundleName = hit.bundleName;
                    assetName = hit.assetName;
                    matchedKey = key;
                    break;
                }

                _lipSyncLookupCache[key] = default;
            }

            if (!string.IsNullOrEmpty(bundleName) && !string.IsNullOrEmpty(assetName))
            {
                if (LooksLikeSceneBundleName(bundleName))
                {
                    Debug.LogWarning(
                        $"[AnimPlayer] LipSync catalog hit scene bundle, skip AB load: " +
                        $"'{assetName}' in {bundleName}");
                }
                else
                {
                    var ab = BundleManager.Instance != null
                        ? (BundleManager.Instance.LoadOnly(bundleName) ??
                           BundleManager.Instance.LoadWithDeps(bundleName))
                        : null;
                    if (ab == null)
                    {
                        Debug.LogWarning($"[AnimPlayer] LipSync bundle missing: {bundleName}");
                    }
                    else if (LooksLikeSceneBundleName(ab.name) || IsStreamedSceneAssetBundle(ab))
                    {
                        Debug.LogWarning(
                            $"[AnimPlayer] LipSync skip streamed scene AB: {ab.name}");
                    }
                    else
                    {
                        table = LoadLipSyncTable(ab, assetName);
                        if (IsUsableLipSyncTable(table))
                            source = $"{table.name}/{bundleName} (key={matchedKey}, ab)";
                        else
                            Debug.LogWarning(
                                $"[AnimPlayer] LipSyncTable empty/missing from AB: '{assetName}' in {bundleName}");
                    }
                }
            }
            else
            {
                Debug.Log(
                    $"[AnimPlayer] No LipSync for body='{bodyClip.name}' " +
                    $"(json+catalog miss; keys={string.Join(", ", keys)})");
            }
        }

        if (!IsUsableLipSyncTable(table))
        {
            Debug.LogWarning(
                $"[AnimPlayer] LipSync unavailable for body='{bodyClip.name}' " +
                $"(catalog={bundleName ?? "none"}/{assetName ?? "none"}, keys={string.Join(", ", keys)})");
            return;
        }

        BindLipSync(bodyClip, table, source);
    }

    private void BindLipSync(AnimationClip bodyClip, PRISM.LipSyncTable table, string source)
    {
        _lipSyncTable = table;
        _lipSyncSource = source ?? table.name;
        _lipSyncActive = true;

        var facial = FindFacialController();
        // Mouth-only: keep blink/eye/brow life unless ExpressionEvent owns full face.
        if (facial == null)
        {
            Debug.LogWarning(
                "[AnimPlayer] LipSync table ready but PrismFacialController missing — " +
                "mouth params cannot drive FaceAnimation");
        }
        else
        {
            facial.BeginMouthDrivenExpression();
            if (_liveFullFaceActive && !facial.IsFullParamDriven)
                facial.BeginFullParamDrivenExpression(keepAutoBlink: !UsesExpressionEvents);
            ApplyLipSync(0d);
        }

        // Cheap peak sample (full 7k+ scan was only for logs and added load hitch).
        var peak = 0f;
        var nonZero = 0;
        var step = Mathf.Max(1, table.datas.Length / 256);
        for (var i = 0; i < table.datas.Length; i += step)
        {
            var d = table.datas[i];
            if (d == null) continue;
            var m = Mathf.Max(d.a, Mathf.Max(d.i, Mathf.Max(d.u, Mathf.Max(d.e, d.o))));
            if (m > 0.05f) nonZero++;
            if (m > peak) peak = m;
        }

        Debug.Log(
            $"[AnimPlayer] LipSync loaded: body='{bodyClip.name}', table='{table.name}', " +
            $"frames={table.datas.Length}, fps={table.frameRate}, offset={table.offsetFrame}, " +
            $"dur={table.GetDuration():F2}s, peakMouth={peak:F2}, activeFrames={nonZero}, " +
            $"facial={(facial != null ? "ok" : "MISSING")}, src={_lipSyncSource}");
    }

    private void ApplyLipSync(double time)
    {
        if (!_lipSyncActive || _lipSyncTable == null || _lipSyncTable.datas == null)
            return;

        var datas = _lipSyncTable.datas;
        if (datas.Length == 0)
            return;

        var fps = _lipSyncTable.frameRate > 0 ? _lipSyncTable.frameRate : 60;
        // Game LipSyncController.TimeToTableIndex uses body time + offsetFrame.
        var frame = Mathf.Clamp((int)((float)time * fps), 0, datas.Length - 1);
        frame = Mathf.Clamp(frame + _lipSyncTable.offsetFrame, 0, datas.Length - 1);

        var lip = datas[frame];
        if (lip == null)
            return;

        var facial = FindFacialController();
        if (facial == null)
            return;

        // Ensure mouth ownership if controller was rebound mid-play.
        if (!facial.IsMouthDriven && !facial.IsFullParamDriven && !facial.IsClipDriven)
            facial.BeginMouthDrivenExpression();

        facial.ApplyDrivenLip(lip.a, lip.i, lip.u, lip.e, lip.o);
    }

    private void ConfigureExpressionEvents(
        AnimationClip bodyClip,
        string requestedClipName,
        string rootAnimationLookupName)
    {
        ClearExpressionEvents();
        if (bodyClip == null)
            return;

        var keys = EnumerateExpressionEventKeys(
            bodyClip.name, requestedClipName, rootAnimationLookupName);
        if (keys.Count == 0)
            return;

        string bundleName = null;
        string assetName = null;
        string matchedKey = null;
        foreach (var key in keys)
        {
            if (_expressionEventLookupCache.TryGetValue(key, out var cached))
            {
                if (string.IsNullOrEmpty(cached.bundleName))
                    continue;
                bundleName = cached.bundleName;
                assetName = cached.assetName;
                matchedKey = key;
                break;
            }

            if (TryFindNamedTextOrScriptableEntry(key, out var hit))
            {
                _expressionEventLookupCache[key] = hit;
                bundleName = hit.bundleName;
                assetName = hit.assetName;
                matchedKey = key;
                break;
            }

            _expressionEventLookupCache[key] = default;
        }

        if (string.IsNullOrEmpty(bundleName) || string.IsNullOrEmpty(assetName))
        {
            Debug.Log(
                $"[AnimPlayer] No ExpressionEvent for body='{bodyClip.name}' " +
                $"(tried: {string.Join(", ", keys)})");
            return;
        }

        if (LooksLikeSceneBundleName(bundleName))
        {
            Debug.LogWarning(
                $"[AnimPlayer] ExpressionEvent hit scene bundle, skip: " +
                $"'{assetName}' in {bundleName}");
            return;
        }

        var ab = BundleManager.Instance != null
            ? (BundleManager.Instance.LoadOnly(bundleName) ??
               BundleManager.Instance.LoadWithDeps(bundleName))
            : null;
        if (ab == null)
        {
            Debug.LogWarning($"[AnimPlayer] ExpressionEvent bundle missing: {bundleName}");
            return;
        }
        if (IsStreamedSceneAssetBundle(ab))
        {
            Debug.LogWarning(
                $"[AnimPlayer] ExpressionEvent skip streamed scene AB: {ab.name}");
            return;
        }

        var data = LoadExpressionEventData(ab, assetName);
        if (data == null || data.events == null || data.events.Length == 0)
        {
            Debug.LogWarning(
                $"[AnimPlayer] ExpressionEvent empty/missing: '{assetName}' in {bundleName}");
            return;
        }

        _expressionEventData = data;
        _expressionEventSource = $"{assetName}/{bundleName} (key={matchedKey})";
        CompileExpressionEvents(data);
        _expressionEventActive = _expressionEvents.Count > 0;
        if (!_expressionEventActive)
            return;

        RefreshLiveFaceOwnership();
        ApplyExpressionEvents(0d);
        Debug.Log(
            $"[AnimPlayer] ExpressionEvent loaded: body='{bodyClip.name}', " +
            $"events={_expressionEvents.Count}, src={_expressionEventSource}");
    }

    private void CompileExpressionEvents(PRISM.ExpressionEventData data)
    {
        _expressionEvents.Clear();
        if (data?.events == null)
            return;

        foreach (var ev in data.events)
        {
            if (ev == null || string.IsNullOrEmpty(ev.eventName))
                continue;
            if (!TryParseExpressionMoveType(ev.eventName, out var moveType))
                continue;

            _expressionEvents.Add(new CompiledExpressionEvent
            {
                MoveType = moveType,
                StartFrame = ev.startFrame,
                Arg1 = ParseIntArg(ev.arg1),
                Arg2 = ParseIntArg(ev.arg2),
                FrameRate = ev.FrameRate > 0 ? ev.FrameRate : 60
            });
        }

        _expressionEvents.Sort((a, b) => a.StartFrame.CompareTo(b.StartFrame));
    }

    private void ApplyExpressionEvents(double time)
    {
        if (!_expressionEventActive || _expressionEvents.Count == 0)
            return;

        var facial = FindFacialController();
        if (facial == null)
            return;

        // Hold last event of each channel at/before current time (game style).
        var eyelidIdx = -1;
        var browIdx = -1;
        var gazeIdx = -1;
        var mouthIdx = -1;

        for (var i = 0; i < _expressionEvents.Count; i++)
        {
            var ev = _expressionEvents[i];
            var fps = ev.FrameRate > 0 ? ev.FrameRate : 60;
            var startTime = ev.StartFrame / (double)fps;
            if (startTime > time)
                break;

            var mt = ev.MoveType;
            if (mt <= PRISM.ExpressionMoveType.EyelidEnd)
                eyelidIdx = i;
            else if (mt == PRISM.ExpressionMoveType.ChangeTarget ||
                     mt == PRISM.ExpressionMoveType.EyeLimit)
                gazeIdx = i;
            else if (mt >= PRISM.ExpressionMoveType.EyebrowNormal &&
                     mt <= PRISM.ExpressionMoveType.EyebrowAddEnd)
                browIdx = i;
            else if (mt >= PRISM.ExpressionMoveType.MouthNormal &&
                     mt <= PRISM.ExpressionMoveType.MouthEnd)
                mouthIdx = i;
        }

        if (eyelidIdx >= 0)
        {
            var ev = _expressionEvents[eyelidIdx];
            var isOneShot = ev.MoveType == PRISM.ExpressionMoveType.Blink ||
                            ev.MoveType == PRISM.ExpressionMoveType.BlinkSmile;
            if (eyelidIdx != _expressionLastEyelidIndex)
            {
                ApplyEyelidEvent(facial, ev);
                _expressionLastEyelidIndex = eyelidIdx;
            }
            else if (!isOneShot)
            {
                // Hold continuous eyelid states every frame.
                ApplyEyelidEvent(facial, ev);
            }
        }

        if (browIdx >= 0)
        {
            ApplyBrowEvent(facial, _expressionEvents[browIdx]);
            _expressionLastBrowIndex = browIdx;
        }

        if (gazeIdx >= 0 && gazeIdx != _expressionLastGazeIndex)
        {
            ApplyGazeEvent(facial, _expressionEvents[gazeIdx]);
            _expressionLastGazeIndex = gazeIdx;
        }

        // MouthNormal / MouthOverwriteLip / MouthLipSerious only when no LipSync table.
        if (mouthIdx >= 0 && !_lipSyncActive)
        {
            ApplyMouthEvent(facial, _expressionEvents[mouthIdx]);
            _expressionLastMouthIndex = mouthIdx;
        }
    }

    private static void ApplyEyelidEvent(
        PrismFacialController facial, CompiledExpressionEvent ev)
    {
        switch (ev.MoveType)
        {
            case PRISM.ExpressionMoveType.OpenEye:
                facial.ApplyDrivenEyes(0f, 0f);
                break;
            case PRISM.ExpressionMoveType.CloseEye:
                facial.ApplyDrivenEyes(1f, 1f);
                break;
            case PRISM.ExpressionMoveType.Blink:
                facial.ForceBlink();
                break;
            case PRISM.ExpressionMoveType.WinkL:
                facial.ApplyDrivenEyes(1f, 0f);
                break;
            case PRISM.ExpressionMoveType.WinkR:
                facial.ApplyDrivenEyes(0f, 1f);
                break;
            case PRISM.ExpressionMoveType.OpenEyeSmile:
                facial.ApplyDrivenEyes(0f, 0f, 1f, 1f);
                break;
            case PRISM.ExpressionMoveType.CloseEyeSmile:
                facial.ApplyDrivenEyes(1f, 1f, 1f, 1f);
                break;
            case PRISM.ExpressionMoveType.BlinkSmile:
                facial.ApplyDrivenEyes(0f, 0f, 1f, 1f);
                facial.ForceBlink();
                break;
            case PRISM.ExpressionMoveType.WinkLSmile:
                facial.ApplyDrivenEyes(1f, 0f, 1f, 1f);
                break;
            case PRISM.ExpressionMoveType.WinkRSmile:
                facial.ApplyDrivenEyes(0f, 1f, 1f, 1f);
                break;
            case PRISM.ExpressionMoveType.EyelidEnd:
                facial.ApplyDrivenEyes(0f, 0f);
                break;
        }
    }

    private static void ApplyBrowEvent(
        PrismFacialController facial, CompiledExpressionEvent ev)
    {
        switch (ev.MoveType)
        {
            case PRISM.ExpressionMoveType.EyebrowNormal:
            case PRISM.ExpressionMoveType.EyebrowEnd:
            case PRISM.ExpressionMoveType.EyebrowAddNone:
            case PRISM.ExpressionMoveType.EyebrowAddEnd:
                facial.ApplyDrivenBrows(null);
                break;
            case PRISM.ExpressionMoveType.EyebrowSad:
                facial.ApplyDrivenBrows("EyeBrowSad");
                break;
            case PRISM.ExpressionMoveType.EyebrowSerious:
                facial.ApplyDrivenBrows("EyeBrowSerious");
                break;
            case PRISM.ExpressionMoveType.EyebrowUnique:
                facial.ApplyDrivenBrows("EyeBrowUnique");
                break;
            case PRISM.ExpressionMoveType.EyebrowUp:
            case PRISM.ExpressionMoveType.EyebrowAddUp:
                facial.ApplyDrivenBrows("EyeBrowUp");
                break;
            case PRISM.ExpressionMoveType.EyebrowDown:
            case PRISM.ExpressionMoveType.EyebrowAddDown:
                facial.ApplyDrivenBrows("EyeBrowDown");
                break;
        }
    }

    private static void ApplyGazeEvent(
        PrismFacialController facial, CompiledExpressionEvent ev)
    {
        // arg1/arg2 often encode look target indices; without scene targets use soft defaults.
        if (ev.MoveType == PRISM.ExpressionMoveType.EyeLimit)
            return;
        // Keep gaze at rest unless FaceAnimParam position curve is present.
        facial.ApplyDrivenGaze(0f, 0f);
    }

    private static void ApplyMouthEvent(
        PrismFacialController facial, CompiledExpressionEvent ev)
    {
        switch (ev.MoveType)
        {
            case PRISM.ExpressionMoveType.MouthNormal:
            case PRISM.ExpressionMoveType.MouthEnd:
                facial.ApplyDrivenLip(0f, 0f, 0f, 0f, 0f);
                break;
            case PRISM.ExpressionMoveType.MouthLipSerious:
                facial.ApplyDrivenLip(0f, 0f, 0f, 0f, 0f, serious: 1f);
                break;
            case PRISM.ExpressionMoveType.MouthOverwriteLip:
                // Overwrite mode still needs LipSync samples; no-op without table.
                break;
        }
    }

    private void ConfigureFaceAnimParam(
        AnimationClip bodyClip,
        string requestedClipName,
        string rootAnimationLookupName)
    {
        ClearFaceAnimParam();
        if (bodyClip == null)
            return;

        var keys = EnumerateFaceAnimParamKeys(
            bodyClip.name, requestedClipName, rootAnimationLookupName);
        if (keys.Count == 0)
            return;

        string bundleName = null;
        string assetName = null;
        string matchedKey = null;
        foreach (var key in keys)
        {
            if (_faceAnimParamLookupCache.TryGetValue(key, out var cached))
            {
                if (string.IsNullOrEmpty(cached.bundleName))
                    continue;
                bundleName = cached.bundleName;
                assetName = cached.assetName;
                matchedKey = key;
                break;
            }

            if (TryFindNamedTextOrScriptableEntry(key, out var hit))
            {
                _faceAnimParamLookupCache[key] = hit;
                bundleName = hit.bundleName;
                assetName = hit.assetName;
                matchedKey = key;
                break;
            }

            _faceAnimParamLookupCache[key] = default;
        }

        if (string.IsNullOrEmpty(bundleName) || string.IsNullOrEmpty(assetName))
        {
            Debug.Log(
                $"[AnimPlayer] No FaceAnimParam for body='{bodyClip.name}' " +
                $"(tried: {string.Join(", ", keys)})");
            return;
        }

        if (LooksLikeSceneBundleName(bundleName))
        {
            Debug.LogWarning(
                $"[AnimPlayer] FaceAnimParam hit scene bundle, skip: " +
                $"'{assetName}' in {bundleName}");
            return;
        }

        var ab = BundleManager.Instance != null
            ? (BundleManager.Instance.LoadOnly(bundleName) ??
               BundleManager.Instance.LoadWithDeps(bundleName))
            : null;
        if (ab == null)
        {
            Debug.LogWarning($"[AnimPlayer] FaceAnimParam bundle missing: {bundleName}");
            return;
        }
        if (IsStreamedSceneAssetBundle(ab))
        {
            Debug.LogWarning(
                $"[AnimPlayer] FaceAnimParam skip streamed scene AB: {ab.name}");
            return;
        }

        var curve = LoadFaceAnimParamCurve(ab, assetName);
        if (curve == null)
        {
            Debug.LogWarning(
                $"[AnimPlayer] FaceAnimParam empty/missing: '{assetName}' in {bundleName}");
            return;
        }

        _faceAnimParamCurve = curve;
        _faceAnimParamSource = $"{assetName}/{bundleName} (key={matchedKey})";
        _faceAnimParamActive = true;
        RefreshLiveFaceOwnership();
        ApplyFaceAnimParam(0d);
        Debug.Log(
            $"[AnimPlayer] FaceAnimParam loaded: body='{bodyClip.name}', " +
            $"preset={curve.isPreset}, fps={curve.FrameRate}, src={_faceAnimParamSource}");
    }

    private void ApplyFaceAnimParam(double time)
    {
        if (!_faceAnimParamActive || _faceAnimParamCurve == null)
            return;

        var facial = FindFacialController();
        if (facial == null)
            return;

        var c = _faceAnimParamCurve;
        var t = (float)time;

        // Eye / brow channels from curves. Mouth stays with LipSync when present.
        if (!_lipSyncActive)
        {
            facial.ApplyDrivenLip(
                EvalCurve(c.Mouth_A, t),
                EvalCurve(c.Mouth_I, t),
                EvalCurve(c.Mouth_U, t),
                EvalCurve(c.Mouth_E, t),
                EvalCurve(c.Mouth_O, t),
                EvalCurve(c.MouthSerious, t));
        }

        facial.ApplyDrivenEyes(
            EvalCurve(c.EyeLClose, t),
            EvalCurve(c.EyeRClose, t),
            EvalCurve(c.EyeLSmile, t),
            EvalCurve(c.EyeRSmile, t));

        // Pick dominant brow curve (simple max).
        var serious = EvalCurve(c.EyeBrowSerious, t);
        var sad = EvalCurve(c.EyeBrowSad, t);
        var unique = EvalCurve(c.EyeBrowUnique, t);
        var up = EvalCurve(c.EyeBrowUp, t);
        var down = EvalCurve(c.EyeBrowDown, t);
        var bestName = (string)null;
        var best = 0.05f;
        if (serious > best) { best = serious; bestName = "EyeBrowSerious"; }
        if (sad > best) { best = sad; bestName = "EyeBrowSad"; }
        if (unique > best) { best = unique; bestName = "EyeBrowUnique"; }
        if (up > best) { best = up; bestName = "EyeBrowUp"; }
        if (down > best) { best = down; bestName = "EyeBrowDown"; }
        facial.ApplyDrivenBrows(bestName, best);

        if (c.positionList != null && c.positionList.Length > 0 && c.positionIndex != null)
        {
            var idx = Mathf.Clamp(
                Mathf.RoundToInt(c.positionIndex.Evaluate(t)),
                0,
                c.positionList.Length - 1);
            var p = c.positionList[idx];
            // Map authored look offset into iris UV range.
            facial.ApplyDrivenGaze(
                Mathf.Clamp(p.x, -1f, 1f),
                Mathf.Clamp(p.y, -1f, 1f));
        }
    }

    private static float EvalCurve(AnimationCurve curve, float t)
    {
        return curve != null && curve.length > 0 ? Mathf.Clamp01(curve.Evaluate(t)) : 0f;
    }

    private List<string> EnumerateExpressionEventKeys(
        string bodyClipName,
        string requestedClipName,
        string rootAnimationLookupName)
    {
        // Game: "{0}_{1:D2}_exp.json"  e.g. fuysos_18_exp.json
        var stems = EnumerateLiveSongStems(bodyClipName, requestedClipName, rootAnimationLookupName);
        var keys = new List<string>();
        var charId = ResolveCurrentCharacterNumericId();
        foreach (var stem in stems)
        {
            if (!string.IsNullOrEmpty(charId))
            {
                AddUnique(keys, $"{stem}_{charId}_exp.json");
                AddUnique(keys, $"{stem}_{charId}_exp");
                AddUnique(keys, $"{stem}_{charId}.exp.json");
            }
            AddUnique(keys, $"{stem}_exp.json");
            AddUnique(keys, $"{stem}_exp");
        }
        return keys;
    }

    private List<string> EnumerateFaceAnimParamKeys(
        string bodyClipName,
        string requestedClipName,
        string rootAnimationLookupName)
    {
        // Game suffixes: _animparam.json / _faceactset.json
        var stems = EnumerateLiveSongStems(bodyClipName, requestedClipName, rootAnimationLookupName);
        var keys = new List<string>();
        var charToken = ResolveCurrentCharacterLipToken();
        var charId = ResolveCurrentCharacterNumericId();
        foreach (var stem in stems)
        {
            if (!string.IsNullOrEmpty(charToken))
            {
                AddUnique(keys, $"{stem}_{charToken}_animparam.json");
                AddUnique(keys, $"{stem}_{charToken}_animParam.json");
                AddUnique(keys, $"{stem}_{charToken}_faceactset.json");
                AddUnique(keys, $"{stem}_{charToken}_animparam");
                AddUnique(keys, $"{stem}_{charToken}_faceactset");
            }
            if (!string.IsNullOrEmpty(charId))
            {
                AddUnique(keys, $"{stem}_{charId}_animparam.json");
                AddUnique(keys, $"{stem}_{charId}_faceactset.json");
            }
            AddUnique(keys, $"{stem}_animparam.json");
            AddUnique(keys, $"{stem}_animParam.json");
            AddUnique(keys, $"{stem}_faceactset.json");
            AddUnique(keys, $"{stem}_animparam");
            AddUnique(keys, $"{stem}_faceactset");
        }
        return keys;
    }

    private List<string> EnumerateLiveSongStems(
        string bodyClipName,
        string requestedClipName,
        string rootAnimationLookupName)
    {
        var keys = new List<string>();
        void addStem(string raw)
        {
            var stem = NormalizeLipSyncStem(raw);
            if (string.IsNullOrEmpty(stem))
                return;
            if (!keys.Contains(stem))
                keys.Add(stem);
        }

        addStem(bodyClipName);
        addStem(requestedClipName);
        addStem(rootAnimationLookupName);

        var expanded = new List<string>(keys);
        foreach (var stem in expanded)
        {
            var stripped = StripLiveNumericPrefix(stem);
            if (!string.IsNullOrEmpty(stripped) && !keys.Contains(stripped))
                keys.Add(stripped);
        }
        return keys;
    }

    private static string ResolveCurrentCharacterNumericId()
    {
        var id = CharacterLoader.Instance != null
            ? CharacterLoader.Instance.CurrentCharacterId
            : null;
        if (string.IsNullOrEmpty(id))
            return null;
        // Game path uses D2: 18 → "18"
        if (int.TryParse(id, out var n))
            return n.ToString("D2");
        return id;
    }

    private static void AddUnique(List<string> list, string value)
    {
        if (string.IsNullOrEmpty(value))
            return;
        if (!list.Contains(value))
            list.Add(value);
    }

    private static int ParseIntArg(string raw)
    {
        if (string.IsNullOrEmpty(raw))
            return 0;
        return int.TryParse(raw, out var v) ? v : 0;
    }

    private static bool TryParseExpressionMoveType(string name, out PRISM.ExpressionMoveType moveType)
    {
        moveType = default;
        if (string.IsNullOrEmpty(name))
            return false;
        // Accept enum names and integer codes.
        if (int.TryParse(name, out var code) &&
            Enum.IsDefined(typeof(PRISM.ExpressionMoveType), code))
        {
            moveType = (PRISM.ExpressionMoveType)code;
            return true;
        }
        return Enum.TryParse(name, ignoreCase: true, out moveType);
    }

    private bool TryFindNamedTextOrScriptableEntry(
        string key, out (string bundleName, string assetName) hit)
    {
        // Reuse LipSync catalog scan: match asset/container name.
        return TryFindLipSyncEntry(key, out hit);
    }

    private static PRISM.ExpressionEventData LoadExpressionEventData(
        AssetBundle bundle, string expectedName)
    {
        if (bundle == null)
            return null;
        if (LooksLikeSceneBundleName(bundle.name) || IsStreamedSceneAssetBundle(bundle))
            return null;

        // 1) Typed ScriptableObject shell
        try
        {
            var asset = bundle.LoadAsset<PRISM.ExpressionEventAsset>(expectedName);
            if (asset != null && asset.data != null)
                return asset.data;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load ExpressionEventAsset failed: {expectedName}, {e.Message}");
        }

        // 2) TextAsset JSON
        try
        {
            var text = bundle.LoadAsset<TextAsset>(expectedName);
            if (text == null && !expectedName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                text = bundle.LoadAsset<TextAsset>(expectedName + ".json");
            if (text != null && !string.IsNullOrEmpty(text.text))
            {
                var data = JsonUtility.FromJson<PRISM.ExpressionEventData>(text.text);
                if (data != null)
                    return data;
                // Some payloads wrap under { "data": { ... } }
                var wrapped = JsonUtility.FromJson<ExpressionEventJsonWrap>(text.text);
                if (wrapped?.data != null)
                    return wrapped.data;
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load ExpressionEvent TextAsset failed: {expectedName}, {e.Message}");
        }

        // No LoadAllAssets — scene/mis-hit bundles freeze the player.
        return null;
    }

    [Serializable]
    private sealed class ExpressionEventJsonWrap
    {
        public PRISM.ExpressionEventData data;
    }

    private static PRISM.FaceAnimParamCurve LoadFaceAnimParamCurve(
        AssetBundle bundle, string expectedName)
    {
        if (bundle == null)
            return null;
        if (LooksLikeSceneBundleName(bundle.name) || IsStreamedSceneAssetBundle(bundle))
            return null;

        try
        {
            var asset = bundle.LoadAsset<PRISM.FaceAnimParamAsset>(expectedName);
            if (asset != null && asset.animParamCurve != null)
                return asset.animParamCurve;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load FaceAnimParamAsset failed: {expectedName}, {e.Message}");
        }

        try
        {
            var text = bundle.LoadAsset<TextAsset>(expectedName);
            if (text == null && !expectedName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                text = bundle.LoadAsset<TextAsset>(expectedName + ".json");
            if (text != null && !string.IsNullOrEmpty(text.text))
            {
                var curve = JsonUtility.FromJson<PRISM.FaceAnimParamCurve>(text.text);
                if (curve != null)
                    return curve;
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load FaceAnimParam TextAsset failed: {expectedName}, {e.Message}");
        }

        // No LoadAllAssets fallback — freezes on wrong/scene bundles.
        return null;
    }

    private List<string> EnumerateLipSyncKeys(
        string bodyClipName,
        string requestedClipName,
        string rootAnimationLookupName)
    {
        var keys = new List<string>();
        void addStem(string raw)
        {
            var stem = NormalizeLipSyncStem(raw);
            if (string.IsNullOrEmpty(stem))
                return;
            if (!keys.Contains(stem))
                keys.Add(stem);
        }

        addStem(bodyClipName);
        addStem(requestedClipName);
        addStem(rootAnimationLookupName);

        // 019_FuySOS / 019_fuysos.anim → fuysos
        var expanded = new List<string>(keys);
        foreach (var stem in expanded)
        {
            var stripped = StripLiveNumericPrefix(stem);
            if (!string.IsNullOrEmpty(stripped) && !keys.Contains(stripped))
                keys.Add(stripped);
        }

        var charToken = ResolveCurrentCharacterLipToken();
        if (string.IsNullOrEmpty(charToken))
            return keys;

        // Prefer song_character (fuysos_fuyuko) over bare song.
        var withChar = new List<string>();
        foreach (var stem in keys)
        {
            if (stem.IndexOf('_') >= 0 &&
                stem.EndsWith(charToken, StringComparison.OrdinalIgnoreCase))
            {
                withChar.Add(stem);
                continue;
            }
            withChar.Add(stem + "_" + charToken);
        }

        // Character-qualified names first, then bare stems as fallback.
        var ordered = new List<string>();
        foreach (var k in withChar)
            if (!ordered.Contains(k))
                ordered.Add(k);
        foreach (var k in keys)
            if (!ordered.Contains(k))
                ordered.Add(k);
        return ordered;
    }

    private static string StripLiveNumericPrefix(string stem)
    {
        if (string.IsNullOrEmpty(stem))
            return stem;
        // 019_fuysos / 005_stwing → fuysos / stwing
        var parts = stem.Split('_');
        if (parts.Length < 2)
            return stem;
        if (parts[0].Length >= 2 && parts[0].Length <= 4 && parts[0].All(char.IsDigit))
            return string.Join("_", parts, 1, parts.Length - 1);
        return stem;
    }

    private static string NormalizeLipSyncStem(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        value = value.Replace('\\', '/');
        var slash = value.LastIndexOf('/');
        if (slash >= 0)
            value = value.Substring(slash + 1);
        value = value.Trim();
        if (value.EndsWith(".playable", StringComparison.OrdinalIgnoreCase))
            value = value.Substring(0, value.Length - 9);
        if (value.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
            value = value.Substring(0, value.Length - 5);
        if (value.EndsWith(".asset", StringComparison.OrdinalIgnoreCase))
            value = value.Substring(0, value.Length - 6);
        // Drop trailing "_root" used by root curve assets.
        if (value.EndsWith("_root", StringComparison.OrdinalIgnoreCase))
            value = value.Substring(0, value.Length - 5);
        return value.ToLowerInvariant();
    }

    private static string ResolveCurrentCharacterLipToken()
    {
        var id = CharacterLoader.Instance != null
            ? CharacterLoader.Instance.CurrentCharacterId
            : null;
        if (string.IsNullOrEmpty(id))
            return null;

        // Asset names use first-name tokens: fuysos_fuyuko, not full display names.
        return id switch
        {
            "1" => "mano",
            "2" => "hiori",
            "3" => "meguru",
            "4" => "kogane",
            "5" => "mamimi",
            "6" => "sakuya",
            "7" => "yuika",
            "8" => "kiriko",
            "9" => "kaho",
            "10" => "chiyoko",
            "11" => "juri",
            "12" => "rinze",
            "13" => "natsuha",
            "14" => "amana",
            "15" => "tenka",
            "16" => "chiyuki",
            "17" => "asahi",
            "18" => "fuyuko",
            "19" => "mei",
            "20" => "toru",
            "21" => "madoka",
            "22" => "koito",
            "23" => "hinana",
            "24" => "nichika",
            "25" => "mikoto",
            "26" => "luca",
            "27" => "hana",
            "28" => "haruki",
            _ => null
        };
    }

    private bool TryFindLipSyncEntry(string key, out (string bundleName, string assetName) hit)
    {
        hit = default;
        if (string.IsNullOrEmpty(key))
            return false;

        EnsureAssetNameIndex();
        if (_assetNameIndex == null || _assetNameIndex.Count == 0)
            return false;

        var expectedAssetKey = NormalizeAssetKey(key);
        var expectedContainerKey = NormalizeAssetKey(key + ".asset");
        if (string.IsNullOrEmpty(expectedAssetKey) && string.IsNullOrEmpty(expectedContainerKey))
            return false;

        if (!string.IsNullOrEmpty(expectedAssetKey) &&
            _assetNameIndex.TryGetValue(expectedAssetKey, out hit) &&
            !LooksLikeSceneBundleName(hit.bundleName))
            return true;

        if (!string.IsNullOrEmpty(expectedContainerKey) &&
            expectedContainerKey != expectedAssetKey &&
            _assetNameIndex.TryGetValue(expectedContainerKey, out hit) &&
            !LooksLikeSceneBundleName(hit.bundleName))
            return true;

        hit = default;
        return false;
    }

    private void EnsureAssetNameIndex()
    {
        var database = CharacterDatabase.Instance;
        var entries = database?.AllEntries;
        var count = entries != null ? entries.Count : 0;
        if (_assetNameIndex != null && _assetNameIndexSourceCount == count)
            return;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        _assetNameIndex = new Dictionary<string, (string bundleName, string assetName)>(
            Math.Max(1024, count),
            StringComparer.Ordinal);
        _assetNameIndexSourceCount = count;
        if (entries == null)
            return;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry == null || string.IsNullOrEmpty(entry.BundleName))
                continue;
            if (LooksLikeSceneBundleEntry(entry))
                continue;

            if (entry.assets != null)
            {
                for (var a = 0; a < entry.assets.Count; a++)
                {
                    var asset = entry.assets[a];
                    if (asset == null || string.IsNullOrEmpty(asset.name))
                        continue;
                    var key = NormalizeAssetKey(asset.name);
                    if (string.IsNullOrEmpty(key) || _assetNameIndex.ContainsKey(key))
                        continue;
                    _assetNameIndex[key] = (entry.BundleName, asset.name);
                }
            }

            if (entry.containers != null)
            {
                for (var c = 0; c < entry.containers.Count; c++)
                {
                    var container = entry.containers[c];
                    if (string.IsNullOrEmpty(container))
                        continue;
                    var key = NormalizeAssetKey(container);
                    if (string.IsNullOrEmpty(key) || _assetNameIndex.ContainsKey(key))
                        continue;
                    var assetName = Path.GetFileNameWithoutExtension(container.Replace('\\', '/'));
                    if (string.IsNullOrEmpty(assetName))
                        assetName = container;
                    _assetNameIndex[key] = (entry.BundleName, assetName);
                }
            }
        }

        sw.Stop();
        Debug.Log(
            $"[AnimPlayer] Asset name index built: keys={_assetNameIndex.Count}, " +
            $"entries={count}, ms={sw.ElapsedMilliseconds}");
    }

    private static bool LooksLikeSceneBundleEntry(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null)
            return false;
        if (LooksLikeSceneBundleName(entry.BundleName))
            return true;
        if (entry.containers != null)
        {
            for (var i = 0; i < entry.containers.Count; i++)
            {
                var c = entry.containers[i];
                if (!string.IsNullOrEmpty(c) &&
                    c.IndexOf(".unity", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
        }
        if (entry.assets != null)
        {
            for (var i = 0; i < entry.assets.Count; i++)
            {
                var a = entry.assets[i];
                if (a == null)
                    continue;
                if (!string.IsNullOrEmpty(a.type) &&
                    a.type.IndexOf("Scene", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                if (!string.IsNullOrEmpty(a.name) &&
                    a.name.IndexOf(".unity", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
        }
        return false;
    }

    private static bool LooksLikeSceneBundleName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;
        return name.IndexOf(".unity", StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool IsStreamedSceneAssetBundle(AssetBundle bundle)
    {
        // Hash-named scene ABs often lack ".unity" in bundle.name; Unity marks them.
        return bundle != null && bundle.isStreamedSceneAssetBundle;
    }

    private static PRISM.LipSyncTable LoadLipSyncTable(AssetBundle bundle, string expectedName)
    {
        if (bundle == null)
            return null;
        if (LooksLikeSceneBundleName(bundle.name) || IsStreamedSceneAssetBundle(bundle))
            return null;

        try
        {
            var table = bundle.LoadAsset<PRISM.LipSyncTable>(expectedName);
            if (IsUsableLipSyncTable(table))
                return table;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load LipSyncTable by name failed: {expectedName}, {e.Message}");
        }

        try
        {
            var withAsset = expectedName.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)
                ? expectedName
                : expectedName + ".asset";
            var table = bundle.LoadAsset<PRISM.LipSyncTable>(withAsset);
            if (IsUsableLipSyncTable(table))
                return table;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load LipSyncTable by container failed: {expectedName}, {e.Message}");
        }

        // Avoid LoadAllAssets — on large/mis-hit bundles this freezes the player.
        return null;
    }

    private static bool IsUsableLipSyncTable(PRISM.LipSyncTable table)
    {
        return table != null && table.datas != null && table.datas.Length > 0;
    }

    /// <summary>
    /// Offline LipSync recovered from game MonoBehaviour typetree dumps.
    /// Unity cannot type-deserialize foreign AB scripts without matching assembly.
    /// </summary>
    private static PRISM.LipSyncTable LoadLipSyncTableFromJson(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;

        var stem = NormalizeLipSyncStem(key);
        if (string.IsNullOrEmpty(stem))
            return null;

        var candidates = new[]
        {
            PrismDataPaths.Resolve($"PrismData/lipsync/{stem}.json"),
            Path.Combine(Application.streamingAssetsPath, "PrismData", "lipsync", stem + ".json"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "PrismViewer_logs",
                stem + "_typetree.json"),
        };

        string path = null;
        foreach (var candidate in candidates)
        {
            if (string.IsNullOrEmpty(candidate) || !System.IO.File.Exists(candidate))
                continue;
            path = candidate;
            break;
        }

        if (path == null)
            return null;

        try
        {
            var json = System.IO.File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
                return null;

            // Compact export: { name, frameRate, offsetFrame, datas:[{a,i,u,e,o},...] }
            // Typetree dump: { m_Name, frameRate, offsetFrame, datas:[...] }
            var parsed = JsonUtility.FromJson<LipSyncJsonRoot>(json);
            if (parsed == null || parsed.datas == null || parsed.datas.Length == 0)
            {
                // JsonUtility cannot parse anonymous typetree with nested m_GameObject;
                // fall back to lightweight manual extract for known compact shape only.
                Debug.LogWarning($"[AnimPlayer] LipSync JSON parse empty: {path}");
                return null;
            }

            var table = ScriptableObject.CreateInstance<PRISM.LipSyncTable>();
            table.name = !string.IsNullOrEmpty(parsed.name)
                ? parsed.name
                : (!string.IsNullOrEmpty(parsed.m_Name) ? parsed.m_Name : stem);
            table.frameRate = parsed.frameRate > 0 ? parsed.frameRate : 60;
            table.offsetFrame = parsed.offsetFrame;
            table.datas = new PRISM.LipData[parsed.datas.Length];
            for (var i = 0; i < parsed.datas.Length; i++)
            {
                var src = parsed.datas[i];
                table.datas[i] = new PRISM.LipData
                {
                    a = src != null ? src.a : 0f,
                    i = src != null ? src.i : 0f,
                    u = src != null ? src.u : 0f,
                    e = src != null ? src.e : 0f,
                    o = src != null ? src.o : 0f,
                    tongue = src != null ? src.tongue : 0f,
                    db = src != null ? src.db : 0f,
                };
            }

            Debug.Log(
                $"[AnimPlayer] LipSync JSON loaded: key='{stem}', frames={table.datas.Length}, " +
                $"fps={table.frameRate}, offset={table.offsetFrame}, path={path}");
            return table;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] LipSync JSON failed '{stem}': {e.Message}");
            return null;
        }
    }

    [Serializable]
    sealed class LipSyncJsonRoot
    {
        public string name;
        public string m_Name;
        public int frameRate;
        public int offsetFrame;
        public LipSyncJsonFrame[] datas;
    }

    [Serializable]
    sealed class LipSyncJsonFrame
    {
        public float tongue;
        public float a;
        public float i;
        public float u;
        public float e;
        public float o;
        public float db;
    }

    private void ConfigureGameRootAnimation(AnimationClip clip, GameObject model, string rootAnimationLookupName = null)
    {
        ResetGameRootAnimation();
        if (clip == null || model == null)
            return;

        _gameRootAnimationLookupName = string.IsNullOrEmpty(rootAnimationLookupName)
            ? clip.name
            : rootAnimationLookupName;
        var data = FindGameRootAnimationData(_gameRootAnimationLookupName);
        if (data == null || !data.HasAnyCurve)
            return;

        _gameRootAnimationTarget = model.transform;
        _gameRootAnimationData = data;
        // PRISM.RootAnimation.Setup records Transform.localPosition. Its
        // SetAnimationTime method writes localPosition/localRotation as well.
        _gameRootAnimationStartPosition = _gameRootAnimationTarget.localPosition;
        _gameRootAnimationStartRotation = _gameRootAnimationTarget.localRotation;
        _gameRootAnimationInitialPosition = EvaluateGameRootPosition(data, 0f);
        _gameRootAnimationInitialRotation = EvaluateGameRootRotation(data, 0f);
        _gameRootAnimationScale = GetGameRootTranslationScale(data);
        _gameRootAnimationActive = true;

        Debug.Log($"[AnimPlayer] Game root animation found: clip='{clip.name}', lookup='{_gameRootAnimationLookupName}', " +
                  $"bundle={data.BundleName}, asset='{data.Source}', root={data.Root}, rootScaling={data.RootScaling}, " +
                  $"posKeys={CurveKeyCount(data.PosX)}/{CurveKeyCount(data.PosY)}/{CurveKeyCount(data.PosZ)}, " +
                  $"rotKeys={CurveKeyCount(data.RotX)}/{CurveKeyCount(data.RotY)}/{CurveKeyCount(data.RotZ)}/{CurveKeyCount(data.RotW)}, " +
                  $"initialPos={_gameRootAnimationInitialPosition}, initialRot={_gameRootAnimationInitialRotation.eulerAngles}, " +
                  $"appliedScale={_gameRootAnimationScale:F4}");
    }

    private static float GetGameRootHeightScale()
    {
        var characterId = CharacterLoader.Instance != null
            ? CharacterLoader.Instance.CurrentCharacterId
            : null;
        var body = PrismCharacterBodyParams.Get(characterId);
        var scale = body.Height;
        return !float.IsNaN(scale) && !float.IsInfinity(scale) && scale > 0.0001f
            ? scale
            : 1f;
    }

    private static float GetGameRootTranslationScale(GameRootAnimationData data)
    {
        if (!data.RootScaling) return 1f;
        if (string.Equals(data.Source, PrismSosOpeningMotion.Clip + "_Root", StringComparison.Ordinal))
        {
            // PRISM.RootAnimation.SetAnimationTime reads commonHipsHight
            // when rootScaling is set (0x48D3BDB), not the costume's height
            // multiplier. Verified for the normal-proportion SOS root curve.
            const float commonHipsHeight = 0.9046494f;
            return commonHipsHeight;
        }
        return GetGameRootHeightScale();
    }

    private GameRootAnimationData FindGameRootAnimationData(string clipName)
    {
        var normalizedClip = NormalizeClipName(clipName);
        if (string.IsNullOrEmpty(normalizedClip))
            return null;

        if (_gameRootAnimationCache.TryGetValue(normalizedClip, out var cached))
            return cached;

        var bundleManager = BundleManager.Instance;
        if (bundleManager == null)
            return null;

        var expectedAssetName = normalizedClip + "_Root";
        var expectedScriptableContainerName = normalizedClip.ToLowerInvariant() + "_root.asset";
        var expectedClipContainerName = normalizedClip.ToLowerInvariant() + "_root.anim";

        // O(1) catalog index — never scan ~48k AllEntries on each Play.
        (string bundleName, string assetName) hit = default;
        if (!TryFindNamedTextOrScriptableEntry(expectedAssetName, out hit) &&
            !TryFindNamedTextOrScriptableEntry(expectedScriptableContainerName, out hit) &&
            !TryFindNamedTextOrScriptableEntry(expectedClipContainerName, out hit))
            return null;

        if (LooksLikeSceneBundleName(hit.bundleName))
        {
            Debug.LogWarning(
                $"[AnimPlayer] Game root animation hit scene bundle, skip: " +
                $"'{hit.assetName}' in {hit.bundleName}");
            return null;
        }

        var bundle = bundleManager.LoadOnly(hit.bundleName) ??
                     bundleManager.LoadWithDeps(hit.bundleName);
        if (bundle == null)
        {
            Debug.LogWarning($"[AnimPlayer] Game root animation bundle not found: {hit.bundleName}");
            return null;
        }
        if (IsStreamedSceneAssetBundle(bundle))
        {
            Debug.LogWarning(
                $"[AnimPlayer] Game root skip streamed scene AB: {bundle.name}");
            return null;
        }

        var rootAsset = LoadRootAnimationScriptableObject(
            bundle, expectedAssetName, expectedScriptableContainerName);
        GameRootAnimationData data = null;
        if (rootAsset != null)
            data = ExtractGameRootAnimationData(rootAsset, hit.bundleName);

        if (data == null || !data.HasAnyCurve)
        {
            var rootClip = LoadRootAnimationClip(
                bundle, expectedAssetName, expectedClipContainerName);
            if (rootClip != null)
                data = ExtractGameRootAnimationData(rootClip, hit.bundleName);
        }
        if (data == null || !data.HasAnyCurve)
        {
            Debug.LogWarning(
                $"[AnimPlayer] Game root animation asset has no usable curves or was not found in {hit.bundleName}: " +
                $"{expectedAssetName} / {expectedScriptableContainerName} / {expectedClipContainerName}");
            return null;
        }

        _gameRootAnimationCache[normalizedClip] = data;
        return data;
    }

    private static IEnumerable<string> EnumerateEntryNames(CharacterDatabase.BundleEntry entry)
    {
        if (entry?.containers != null)
            foreach (var container in entry.containers)
                if (!string.IsNullOrEmpty(container))
                    yield return container;

        if (entry?.assets != null)
            foreach (var asset in entry.assets)
                if (!string.IsNullOrEmpty(asset?.name))
                    yield return asset.name;
    }

    private static ScriptableObject LoadRootAnimationScriptableObject(
        AssetBundle bundle,
        string expectedAssetName,
        string expectedContainerName)
    {
        if (bundle == null ||
            LooksLikeSceneBundleName(bundle.name) ||
            IsStreamedSceneAssetBundle(bundle))
            return null;

        ScriptableObject asset = null;

        try
        {
            asset = bundle.LoadAsset<ScriptableObject>(expectedAssetName);
            if (asset != null)
                return asset;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load root asset by name failed: {expectedAssetName}, {e.Message}");
        }

        try
        {
            asset = bundle.LoadAsset<ScriptableObject>(expectedContainerName);
            if (asset != null)
                return asset;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load root asset by container failed: {expectedContainerName}, {e.Message}");
        }

        // Precise LoadAsset only — LoadAllAssets freezes on large ABs.
        return null;
    }

    private static AnimationClip LoadRootAnimationClip(
        AssetBundle bundle,
        string expectedAssetName,
        string expectedContainerName)
    {
        if (bundle == null ||
            LooksLikeSceneBundleName(bundle.name) ||
            IsStreamedSceneAssetBundle(bundle))
            return null;

        try
        {
            var clip = bundle.LoadAsset<AnimationClip>(expectedAssetName);
            if (clip != null)
                return clip;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load root clip by name failed: {expectedAssetName}, {e.Message}");
        }

        try
        {
            var clip = bundle.LoadAsset<AnimationClip>(expectedContainerName);
            if (clip != null)
                return clip;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimPlayer] Load root clip by container failed: {expectedContainerName}, {e.Message}");
        }

        return null;
    }

    private static GameRootAnimationData ExtractGameRootAnimationData(ScriptableObject asset, string bundleName)
    {
        if (asset == null)
            return null;

        var rootField = asset.GetType().GetField(
            "rootCurveData",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var curveData = rootField != null ? rootField.GetValue(asset) : null;
        if (curveData == null)
            return null;

        return new GameRootAnimationData
        {
            Source = asset.name,
            BundleName = bundleName,
            Root = GetFieldValue<bool>(curveData, "root"),
            RootScaling = GetFieldValue<bool>(curveData, "rootScaling"),
            PosX = GetFieldValue<AnimationCurve>(curveData, "pos_x"),
            PosY = GetFieldValue<AnimationCurve>(curveData, "pos_y"),
            PosZ = GetFieldValue<AnimationCurve>(curveData, "pos_z"),
            RotX = GetFieldValue<AnimationCurve>(curveData, "rot_x"),
            RotY = GetFieldValue<AnimationCurve>(curveData, "rot_y"),
            RotZ = GetFieldValue<AnimationCurve>(curveData, "rot_z"),
            RotW = GetFieldValue<AnimationCurve>(curveData, "rot_w"),
        };
    }

    private static GameRootAnimationData ExtractGameRootAnimationData(AnimationClip clip, string bundleName)
    {
        if (clip == null)
            return null;

#if UNITY_EDITOR
        var data = new GameRootAnimationData
        {
            Source = clip.name,
            BundleName = bundleName,
            Root = true,
            RootScaling = false
        };

        foreach (var binding in AnimationUtility.GetCurveBindings(clip))
        {
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve == null)
                continue;

            var property = (binding.propertyName ?? string.Empty).ToLowerInvariant();
            if (!string.IsNullOrEmpty(binding.path))
                continue;

            if (property.EndsWith("localposition.x") || property.EndsWith("position.x") || property == "x")
                data.PosX = curve;
            else if (property.EndsWith("localposition.y") || property.EndsWith("position.y") || property == "y")
                data.PosY = curve;
            else if (property.EndsWith("localposition.z") || property.EndsWith("position.z") || property == "z")
                data.PosZ = curve;
            else if (property.EndsWith("localrotation.x") || property.EndsWith("rotation.x") || property.EndsWith("m_localrotation.x"))
                data.RotX = curve;
            else if (property.EndsWith("localrotation.y") || property.EndsWith("rotation.y") || property.EndsWith("m_localrotation.y"))
                data.RotY = curve;
            else if (property.EndsWith("localrotation.z") || property.EndsWith("rotation.z") || property.EndsWith("m_localrotation.z"))
                data.RotZ = curve;
            else if (property.EndsWith("localrotation.w") || property.EndsWith("rotation.w") || property.EndsWith("m_localrotation.w"))
                data.RotW = curve;
        }

        if (data.HasAnyCurve)
            return data;
#endif

        return null;
    }

    private static T GetFieldValue<T>(object owner, string fieldName)
    {
        if (owner == null || string.IsNullOrEmpty(fieldName))
            return default;

        var field = owner.GetType().GetField(
            fieldName,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (field == null)
            return default;

        var value = field.GetValue(owner);
        return value is T typed ? typed : default;
    }

    private void ApplyGameRootAnimation(double time)
    {
        if (!_gameRootAnimationActive ||
            _gameRootAnimationTarget == null ||
            _gameRootAnimationData == null ||
            _loopDuration <= 0.0)
            return;

        TryApplyGameRootAnimationTo(
            _currentClip,
            _gameRootAnimationTarget,
            time,
            _gameRootAnimationStartPosition,
            _gameRootAnimationStartRotation,
            forceTranslation: _gameRootAnimationPlaybackEnabled,
            forceRotation: _gameRootAnimationPlaybackEnabled);
    }

    public bool TryApplyGameRootAnimationTo(
        AnimationClip clip,
        Transform target,
        double time,
        Vector3 startLocalPosition,
        Quaternion startLocalRotation,
        bool forceTranslation = false,
        bool forceRotation = false)
    {
        if (clip == null || target == null)
            return false;

        var data = _gameRootAnimationData;
        if (data == null ||
            !NormalizeClipName(clip.name).Equals(NormalizeClipName(_currentClip != null ? _currentClip.name : null), StringComparison.OrdinalIgnoreCase))
        {
            var lookupName = !string.IsNullOrEmpty(_gameRootAnimationLookupName)
                ? _gameRootAnimationLookupName
                : clip.name;
            data = FindGameRootAnimationData(lookupName);
        }
        if (data == null || !data.HasAnyCurve)
            return false;

        var duration = clip.length > 0.0 ? clip.length : _loopDuration;
        if (duration <= 0.0)
            duration = 1.0;

        // RootAnimation receives the Timeline time in seconds.  Do not use a
        // modulo here: the last exported frame is exactly clip.length and the
        // original curve evaluator clamps that value to its final key.  A
        // modulo creates an artificial jump back to frame zero at the end.
        var t = Mathf.Clamp((float)time, 0f, (float)duration);

        var position = EvaluateGameRootPosition(data, t);
        var rotation = EvaluateGameRootRotation(data, t);
        var applyTranslation = forceTranslation || ApplyGameRootTranslationInViewer;
        var applyRotation = forceRotation || ApplyGameRootRotationInViewer;
        var scale = GetGameRootTranslationScale(data);

        // This intentionally mirrors PRISM.RootAnimation.SetAnimationTime:
        // curve values are absolute offsets from Setup's local start position,
        // not deltas from the curve's first key. For root=false (019_FuySOS),
        // only X/Z are written and Y/rotation remain at their setup values.
        if (data.Root)
        {
            target.localPosition = applyTranslation
                ? startLocalPosition + position * (scale * scale)
                : startLocalPosition;
            target.localRotation = applyRotation && data.HasRotation
                ? rotation
                : startLocalRotation;
        }
        else
        {
            target.localPosition = applyTranslation
                ? new Vector3(
                    startLocalPosition.x + position.x * scale,
                    startLocalPosition.y,
                    startLocalPosition.z + position.z * scale)
                : startLocalPosition;
            target.localRotation = startLocalRotation;
        }
        return true;
    }

    /// <summary>
    /// Return the local transform captured by PRISM.RootAnimation.Setup before
    /// any curve offset is applied. Exporters need this for the FBX bind/rest
    /// scene; baking the frame-zero trajectory into the bind matrix stretches
    /// meshes whose source bind poses were authored at the setup origin.
    /// </summary>
    public bool TryGetGameRootAnimationStartLocalTransform(
        GameObject model,
        out Vector3 localPosition,
        out Quaternion localRotation)
    {
        localPosition = Vector3.zero;
        localRotation = Quaternion.identity;
        if (!_gameRootAnimationActive || model == null ||
            _gameRootAnimationTarget != model.transform)
            return false;

        localPosition = _gameRootAnimationStartPosition;
        localRotation = _gameRootAnimationStartRotation;
        return true;
    }

    private static Vector3 EvaluateGameRootPosition(GameRootAnimationData data, float time)
    {
        if (data == null)
            return Vector3.zero;

        return new Vector3(
            data.PosX != null ? data.PosX.Evaluate(time) : 0f,
            data.PosY != null ? data.PosY.Evaluate(time) : 0f,
            data.PosZ != null ? data.PosZ.Evaluate(time) : 0f);
    }

    private static Quaternion EvaluateGameRootRotation(GameRootAnimationData data, float time)
    {
        if (data == null || !data.HasRotation)
            return Quaternion.identity;

        var q = new Quaternion(
            data.RotX != null ? data.RotX.Evaluate(time) : 0f,
            data.RotY != null ? data.RotY.Evaluate(time) : 0f,
            data.RotZ != null ? data.RotZ.Evaluate(time) : 0f,
            data.RotW != null ? data.RotW.Evaluate(time) : 1f);

        var length = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        if (length <= 0.0001f || float.IsNaN(length) || float.IsInfinity(length))
            return Quaternion.identity;

        q.x /= length;
        q.y /= length;
        q.z /= length;
        q.w /= length;
        return q;
    }

    private static int CurveKeyCount(AnimationCurve curve) => curve != null ? curve.length : 0;

    private static string NormalizeAssetKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        value = value.Replace('\\', '/');
        var slash = value.LastIndexOf('/');
        if (slash >= 0)
            value = value.Substring(slash + 1);

        var chars = value.ToLowerInvariant()
            .Where(char.IsLetterOrDigit)
            .ToArray();
        return new string(chars);
    }

    private static bool ShouldLockPreviewAncestor(Transform transform, Transform modelRoot)
    {
        if (transform == null) return false;
        if (transform == modelRoot) return true;

        // The node immediately above Hips is the character motion root in these
        // bundles, commonly named "root"/"Root".  Live clips put most full-body
        // movement there.  Locking it prevents the visible pose from changing,
        // even though the humanoid graph is technically playing.
        var name = transform.name ?? string.Empty;
        if (name.Equals("root", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("motionroot", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("root_motion", StringComparison.OrdinalIgnoreCase))
            return false;

        // Keep only the top CharacterModel container stable.  The direct child
        // below it is usually Body/skeleton-root, and Live/Humanoid clips may
        // legitimately write motion there; locking it makes the graph play while
        // the visible mesh appears frozen.
        return false;
    }

    private void InitializeGameMotionStabilizer(AnimationClip clip, GameObject model)
    {
        _gameMotionStabilizerActive = false;
        _supportFoot = SupportFoot.None;
        _leftFoot = null;
        _rightFoot = null;

        if (clip == null || model == null || !clip.humanMotion ||
            _animator == null || _animator.avatar == null || !_animator.avatar.isHuman)
            return;

        _leftFoot = _animator.GetBoneTransform(HumanBodyBones.LeftFoot);
        _rightFoot = _animator.GetBoneTransform(HumanBodyBones.RightFoot);
        if (_leftFoot == null || _rightFoot == null)
            return;

        _leftFootPrevious = _leftFoot.position;
        _rightFootPrevious = _rightFoot.position;
        _previewGroundY = Mathf.Min(_leftFootPrevious.y, _rightFootPrevious.y);
        _previewModelStartPosition = model.transform.position;
        _gameMotionStabilizerActive = true;
    }

    private void ConfigureFootPlantIK(GameObject model, bool active)
    {
        if (model == null || _animator == null)
            return;

        _footPlantIK = model.GetComponent<GameFootPlantIK>();
        if (_footPlantIK == null)
            _footPlantIK = model.AddComponent<GameFootPlantIK>();

        _footPlantIK.Configure(_animator, active);
    }

    private bool ConfigureGameHumanoidIK(GameObject model, AnimationClip clip)
    {
        _gameHumanoidIKActive = false;
        _gameHumanoidIKEvent = null;

        if (model == null || clip == null || !clip.humanMotion ||
            _animator == null || _animator.avatar == null ||
            !_animator.avatar.isValid || !_animator.avatar.isHuman)
            return false;

        var characterIndex = 0;
        if (CharacterLoader.Instance != null &&
            int.TryParse(CharacterLoader.Instance.CurrentCharacterId, out var parsedId))
            characterIndex = parsedId;

        var ikEvent = model.GetComponent<PRISM.HumanoidIKEvent>();
        if (ikEvent == null)
            ikEvent = model.AddComponent<PRISM.HumanoidIKEvent>();

        _gameHumanoidIKEvent = ikEvent;
        _gameHumanoidIKActive = ikEvent.ConfigureForPreview(model, characterIndex) && ikEvent.HasRealGameTarget;

        // No synthetic/self-foot targets. A persistent shell used to be
        // accepted as game IK on the second selection, rotating the feet by
        // over 132 degrees in the native same-clip/same-time regression.

        return _gameHumanoidIKActive;
    }


    private void ApplyGameMotionStabilizer()
    {
        if (!_gameMotionStabilizerActive || _playingModel == null ||
            _leftFoot == null || _rightFoot == null)
            return;

        var modelTransform = _playingModel.transform;
        var stabilizerDelta = CharacterLoader.Instance?.MvRecorder?.IsSimulationFrame == true
            ? PrismMvRecorder.SimulationStep
            : _liveFrameBakeCapture && _liveFrameBakeStep > 0f
            ? _liveFrameBakeStep
            : Time.unscaledDeltaTime;
        var dt = Mathf.Clamp(stabilizerDelta, 1f / 240f, 1f / 15f);

        var left = _leftFoot.position;
        var right = _rightFoot.position;
        var leftContact = IsFootContact(left, _leftFootPrevious, dt);
        var rightContact = IsFootContact(right, _rightFootPrevious, dt);

        if (_supportFoot == SupportFoot.None ||
            !IsCurrentSupportStillUsable(left, right, leftContact, rightContact))
        {
            if (leftContact || rightContact)
            {
                if (leftContact && (!rightContact || left.y <= right.y + 0.015f))
                    SetSupportFoot(SupportFoot.Left, left);
                else
                    SetSupportFoot(SupportFoot.Right, right);
            }
            else
            {
                _supportFoot = SupportFoot.None;
            }
        }

        if (_supportFoot != SupportFoot.None)
        {
            var supportPosition = _supportFoot == SupportFoot.Left ? _leftFoot.position : _rightFoot.position;
            var horizontalCorrection = _supportFootAnchor - supportPosition;
            horizontalCorrection.y = 0f;

            // Safe preview stabilizer: move only the actor/model root, never
            // the IK goal or leg bones.  Keep the correction deliberately small
            // so choreography/root motion is not cancelled and knees cannot fold.
            var maxStep = 0.035f;
            if (horizontalCorrection.magnitude > maxStep)
                horizontalCorrection = horizontalCorrection.normalized * maxStep;
            modelTransform.position += horizontalCorrection * 0.55f;
        }

        _leftFootPrevious = _leftFoot.position;
        _rightFootPrevious = _rightFoot.position;
    }

    private bool IsFootContact(Vector3 position, Vector3 previousPosition, float dt)
    {
        var height = position.y - _previewGroundY;
        var delta = position - previousPosition;
        delta.y = 0f;
        var horizontalSpeed = delta.magnitude / Mathf.Max(dt, 0.0001f);
        return height <= 0.095f && horizontalSpeed <= 2.75f;
    }

    private bool IsCurrentSupportStillUsable(Vector3 left, Vector3 right, bool leftContact, bool rightContact)
    {
        if (_supportFoot == SupportFoot.Left)
            return IsSupportFootStillUsable(left, right);
        if (_supportFoot == SupportFoot.Right)
            return IsSupportFootStillUsable(right, left);
        return false;
    }

    private bool IsSupportFootStillUsable(Vector3 support, Vector3 opposite)
    {
        var height = support.y - _previewGroundY;
        if (height > 0.16f)
            return false;

        if (support.y > opposite.y + 0.12f)
            return false;

        var supportFlat = new Vector3(support.x, 0f, support.z);
        var anchorFlat = new Vector3(_supportFootAnchor.x, 0f, _supportFootAnchor.z);
        return Vector3.Distance(supportFlat, anchorFlat) <= 0.42f;
    }

    private void SetSupportFoot(SupportFoot foot, Vector3 worldPosition)
    {
        _supportFoot = foot;
        _supportFootAnchor = worldPosition;
        _supportFootAnchor.y = _previewGroundY;
    }

    private static List<(Vector3 position, Quaternion rotation)> ProbeHumanoidPose(Animator animator)
    {
        var result = new List<(Vector3 position, Quaternion rotation)>();
        if (animator == null || animator.avatar == null || !animator.avatar.isHuman)
            return result;

        Add(animator, result, HumanBodyBones.Hips);
        Add(animator, result, HumanBodyBones.Head);
        Add(animator, result, HumanBodyBones.LeftHand);
        Add(animator, result, HumanBodyBones.RightHand);
        Add(animator, result, HumanBodyBones.LeftFoot);
        Add(animator, result, HumanBodyBones.RightFoot);
        return result;
    }

    private static void Add(Animator animator, List<(Vector3 position, Quaternion rotation)> result, HumanBodyBones bone)
    {
        var transform = animator.GetBoneTransform(bone);
        if (transform == null) return;
        result.Add((transform.localPosition, transform.localRotation));
    }

    private static float PoseProbeDelta(
        List<(Vector3 position, Quaternion rotation)> before,
        List<(Vector3 position, Quaternion rotation)> after)
    {
        if (before == null || after == null)
            return 0f;

        var count = Math.Min(before.Count, after.Count);
        var delta = 0f;
        for (var i = 0; i < count; i++)
        {
            delta += Vector3.Distance(before[i].position, after[i].position);
            delta += Quaternion.Angle(before[i].rotation, after[i].rotation) / 180f;
        }
        return delta;
    }

    private static string ProbeClipMotionAcrossTimeline(
        AnimationClipPlayable playable,
        PlayableGraph graph,
        Animator animator,
        double duration,
        out float maxDelta)
    {
        maxDelta = 0f;
        if (!playable.IsValid() || !graph.IsValid() || animator == null || duration <= 0.0)
            return "<unavailable>";

        // Keep probes cheap — each Evaluate samples the full humanoid pose.
        var samples = new[]
        {
            Math.Min(1.0d, duration),
            Math.Min(Math.Max(0.5d, duration * 0.5d), duration)
        };

        playable.SetTime(0d);
        graph.Evaluate(0f);
        var basePose = ProbeHumanoidPose(animator);
        var parts = new List<string>();
        foreach (var time in samples.Distinct())
        {
            playable.SetTime(time);
            graph.Evaluate(0f);
            var delta = PoseProbeDelta(basePose, ProbeHumanoidPose(animator));
            maxDelta = Mathf.Max(maxDelta, delta);
            parts.Add($"{time:F1}s:{delta:F4}");
        }

        return string.Join(", ", parts);
    }

    void OnDestroy()
    {
        StopGraph();
        if (Instance == this) Instance = null;
    }

    public List<string> GetAvailableClips(string charId)
    {
        var entries = CharacterDatabase.Instance.GetAnimations(charId);
        return entries.SelectMany(e => e.assets)
            .Where(a => a.type == "AnimationClip")
            .Select(a => a.name)
            .Distinct()
            .ToList();
    }
}
