using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;
using UnityEngine.Timeline;

internal sealed class PrismHomeMvSession : IDisposable
{
    sealed class Performer
    {
        internal readonly CharacterLoader Loader;
        internal readonly AnimationClip Clip;
        internal readonly AnimationClipPlayable Playable;
        internal readonly bool HasRootMotion;

        internal Performer(CharacterLoader loader, AnimationClip clip, AnimationClipPlayable playable, bool hasRootMotion)
        { Loader = loader; Clip = clip; Playable = playable; HasRootMotion = hasRootMotion; }
    }

    readonly List<Performer> _performers = new();
    readonly PrismLiveAudioTransport _clock = new(null);
    PlayableGraph _graph;
    Playable _prop;
    TimelineClip _propClip;

    internal PrismHomeMvCatalog.Scene Source { get; }
    internal GameObject Stage { get; }
    internal Camera Camera { get; }
    internal PrismHomeEnvironment Environment { get; }
    internal PrismHomeFloorReflection FloorReflection { get; private set; }
    internal double Duration => Source.EndFrame / (double)PrismSosOpeningMotion.FrameRate;
    internal double Time { get; private set; }
    internal bool Paused { get; private set; } = true;
    readonly PlayableDirector _director;
    readonly TimelineAsset _timeline;
    readonly Dictionary<int, int> _openingShoes = new();
    readonly int _lobbyShoes;

    internal PrismHomeMvSession(PrismHomeMvCatalog.Scene source, GameObject stage, Camera camera,
        IEnumerable<PRISM.UVScroller> scrollers)
    {
        Source = source;
        Stage = stage;
        Camera = camera;
        Environment = new PrismHomeEnvironment(stage, scrollers);
        if (source.IsLobby)
        {
            var shoes = stage.GetComponent<PRISM.SwitchIDHolder>();
            if (shoes == null || shoes.switchID != "Shoes")
                throw new InvalidOperationException("缺少事务所鞋子预设");
            _lobbyShoes = shoes.switchUnitNo;
        }
        else
        {
            _director = Stage.GetComponentsInChildren<PlayableDirector>(true).Single();
            _timeline = (TimelineAsset)_director.playableAsset;
            ReadOpeningShoeTracks();
        }
        _graph = PlayableGraph.Create(source.Key);
        _graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
    }

    internal void AddAuthoredProp()
    {
        var track = _timeline.GetOutputTracks().OfType<AnimationTrack>().Single();
        var clip = track.GetClips().Single();
        var animator = (Animator)_director.GetGenericBinding(track);
        if (animator == null || clip.asset is not AnimationPlayableAsset { clip: { } } asset)
            throw new InvalidOperationException("缺少主界面道具的动画或绑定：" + Source.Key);
        _prop = asset.CreatePlayable(_graph, animator.gameObject);
        if (!_prop.IsValid()) throw new InvalidOperationException("无法播放主界面道具动作：" + Source.Key);
        _propClip = clip;
        animator.enabled = true;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        AnimationPlayableOutput.Create(_graph, track.name, animator).SetSourcePlayable(_prop);
    }

    internal Light ApplyAuthoredLighting()
    {
        var track = _timeline?.GetOutputTracks().OfType<PRISM.LightingTrack>().Single();
        var bound = track == null ? null : _director.GetGenericBinding(track) as Light;
        var key = Source.StaticKeyPath == null ? bound : Stage.transform.Find(Source.StaticKeyPath)?.GetComponent<Light>();
        if (key == null || !key.enabled || key.type != LightType.Directional ||
            !key.transform.IsChildOf(Stage.transform) || Source.StaticKeyPath != null && bound != null)
            throw new InvalidOperationException("主界面主光与场景绑定不匹配：" + Source.Key);
        if (bound != null)
        {
            // Home's bound light is one constant clip from time zero. Its
            // director holds the final value for the rest of the performance.
            var clip = track.GetClips().Single();
            if (track.mutedInHierarchy || _director.extrapolationMode != DirectorWrapMode.Hold ||
                clip.start != 0d || clip.asset is not PRISM.LightingClip { behaviour: { } light })
                throw new InvalidOperationException("主界面灯光轨无法读取：" + Source.Key);
            key.color = light.color;
            key.intensity = light.intensity;
        }
        return key;
    }

    internal void AddPerformer(CharacterLoader loader, AnimationClip clip, bool hasRootMotion)
    {
        var authored = _openingShoes.TryGetValue(_performers.Count, out var target);
        var switches = loader.CurrentModel.GetComponentsInChildren<PRISM.SwitchModel>(true).Where(mesh => mesh.Id == "Shoes").ToArray();
        if (authored && switches.Length == 0)
            throw new InvalidOperationException("主界面角色缺少换鞋轨绑定的部件：" + loader.CurrentCharacterId);
        foreach (var mesh in switches) mesh.SelectMeshes(Source.IsLobby ? _lobbyShoes : target);
        if (loader.CurrentFacialController is { } face)
            face.UseTimelineBlink(Duration, int.Parse(loader.CurrentCharacterId));

        var animator = loader.CurrentModel.GetComponent<Animator>();
        animator.enabled = true;
        animator.applyRootMotion = false;
        animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        var output = AnimationPlayableOutput.Create(_graph, loader.CurrentCharacterId, animator);
        var playable = AnimationClipPlayable.Create(_graph, clip);
        playable.SetApplyFootIK(false);
        playable.SetApplyPlayableIK(false);
        output.SetSourcePlayable(playable);
        _performers.Add(new Performer(loader, clip, playable, hasRootMotion));
    }

    void ReadOpeningShoeTracks()
    {
        var tracks = _timeline.GetOutputTracks().OfType<PRISM.SwitchModelTrack>()
            .Where(track => !track.mutedInHierarchy).ToArray();
        for (int slot = 0; slot < Source.Actors.Length; slot++)
        {
            var group = "Character" + slot;
            foreach (var track in tracks.Where(track => track.parent is GroupTrack parent && parent.name == group))
            {
                // The source binds each track to the actor in its enclosing group.
                // Some scenes repeat the clip's unitID under three different actors.
                var clip = track.GetClips().Single();
                if (clip.start != 0d || clip.asset is not PRISM.SwitchModelClip { behaviour: { switchID: "Shoes" } shoes })
                    throw new InvalidOperationException("无法读取主界面开场换鞋轨：" + Source.Key + "/" + group);
                _openingShoes.Add(slot, shoes.targetNum);
            }
        }
        if (_openingShoes.Count != tracks.Length)
            throw new InvalidOperationException("主界面换鞋轨缺少角色分组：" + Source.Key);
    }

    internal IEnumerable<CharacterLoader> Actors
    {
        get
        {
            foreach (var performer in _performers) yield return performer.Loader;
        }
    }

    internal void Start()
    {
        Environment.RefreshActiveSurfaces();
        var plane = Stage.GetComponentsInChildren<PRISM.ReflectionPlane>(true).SingleOrDefault();
        if (plane != null) FloorReflection = new PrismHomeFloorReflection(plane, Stage.transform);
        _graph.Play();
        Evaluate(0d);
        foreach (var performer in _performers)
            performer.Loader.InitializeHomeActorPhysics();
        Evaluate(0d);
        Play();
    }

    internal void Tick()
    {
        if (Paused) return;
        var time = _clock.Time;
        if (time >= Duration) { Evaluate(time % Duration); _clock.Play(Time); }
        else Evaluate(time);
    }

    internal void Play()
    {
        if (Time >= Duration) Evaluate(0d);
        _clock.Play(Time);
        Paused = false;
    }

    internal void Pause()
    {
        _clock.Pause();
        Paused = true;
    }

    internal void Seek(double time, bool resume)
    {
        Pause();
        Evaluate(time);
        if (resume && time < Duration) Play();
    }

    void Evaluate(double time)
    {
        Time = time;
        Environment.Evaluate(time);
        foreach (var actor in _performers)
            actor.Playable.SetTime(Source.IsLobby ? time % actor.Clip.length : Math.Min(time, Math.Max(0d, actor.Clip.length - 1e-6d)));
        if (_prop.IsValid())
            _prop.SetTime(_propClip.ToLocalTime(Math.Clamp(time, _propClip.start, _propClip.end - 1e-6d)));
        _graph.Evaluate(0f);
        foreach (var actor in _performers)
        {
            var model = actor.Loader.CurrentModel;
            if (actor.HasRootMotion && !AnimationPlayer.Instance.TryApplyGameRootAnimationTo(actor.Clip, model.transform,
                    time, Vector3.zero, Quaternion.identity, forceTranslation: true, forceRotation: true))
                throw new InvalidOperationException("缺少主界面动作的根位移：" + actor.Clip.name);
            actor.Loader.ApplyHomeActorFacePose(time);
        }
    }

    public void Dispose()
    {
        FloorReflection?.Dispose();
        if (_graph.IsValid()) _graph.Destroy();
        if (Stage != null) Stage.SetActive(false);
        foreach (var actor in _performers)
            if (actor.Loader != null) actor.Loader.DestroyHomeActor();
        if (Stage != null) UnityEngine.Object.Destroy(Stage);
    }
}
