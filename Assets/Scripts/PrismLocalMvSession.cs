using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Playables;
using UnityEngine.Rendering.Universal;
using UnityEngine.Timeline;
using Object = UnityEngine.Object;

internal sealed class PrismLocalMvSession : IDisposable
{
    readonly AssetBundle _bundle;
    readonly GameObject _host;
    readonly PlayableDirector _director;
    readonly AudioClip _audio;
    readonly PrismLiveAudioTransport _transport;
    readonly double _timelineDuration;
    bool _disposed;

    internal Camera Camera { get; }
    internal double Duration { get; }
    internal int PerformerCount { get; }
    internal double AudioDuration => _audio == null ? 0d : _audio.samples / (double)_audio.frequency;
    internal AudioClip Audio => _audio;
    internal double AudibleTime => _transport.AudibleTime;
    internal double Time { get; private set; }
    internal bool Ready { get; private set; }
    internal bool Paused { get; private set; } = true;

    internal PrismLocalMvSession(AssetBundle bundle)
    {
        _bundle = bundle;
        var files = bundle.GetAllAssetNames().Where(path => path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (files.Length != 1) throw new InvalidDataException("演出包需要一个 MV 预制体");
        var prefab = bundle.LoadAsset<GameObject>(files[0]);
        PerformerCount = Validate(prefab);

        _host = new GameObject("PrismLocalMv");
        _host.SetActive(false);
        try
        {
            var root = Object.Instantiate(prefab, _host.transform, false);
            _director = root.GetComponent<PlayableDirector>();
            _director.playOnAwake = false;
            _director.extrapolationMode = DirectorWrapMode.Hold;
            _director.timeUpdateMode = DirectorUpdateMode.Manual;
            _timelineDuration = _director.playableAsset.duration;
            Camera = root.GetComponentInChildren<Camera>(true);
            Camera.enabled = false;
            Camera.tag = "Untagged";

            var source = root.GetComponent<AudioSource>();
            if (source != null)
            {
                _audio = source.clip;
                source.playOnAwake = source.loop = false;
                source.spatialBlend = 0f;
                source.pitch = 1f;
                source.dopplerLevel = 0f;
                if (_audio.loadState == AudioDataLoadState.Unloaded && !_audio.LoadAudioData())
                    throw new InvalidDataException("无法载入演出音轨");
            }
            _transport = new PrismLiveAudioTransport(source);
            Duration = Math.Max(_timelineDuration, AudioDuration);
            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
                animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        }
        catch
        {
            Object.Destroy(_host);
            throw;
        }
    }

    internal static int Validate(GameObject prefab)
    {
        if (prefab == null || !prefab.activeSelf)
            throw new InvalidDataException("演出预制体不可用");
        var directors = prefab.GetComponentsInChildren<PlayableDirector>(true);
        if (directors.Length != 1 || directors[0].gameObject != prefab || !directors[0].enabled ||
            directors[0].playableAsset is not TimelineAsset timeline ||
            !double.IsFinite(timeline.duration) || timeline.duration <= 0d)
            throw new InvalidDataException("预制体根节点需要一个有效的 Unity Timeline");
        if (prefab.GetComponentsInChildren<MonoBehaviour>(true).Any(component =>
                component is not (UniversalAdditionalCameraData or UniversalAdditionalLightData)) ||
            prefab.GetComponentsInChildren<AudioListener>(true).Length != 0)
            throw new InvalidDataException("演出包仅支持 Unity 内置组件，音频由查看器输出");
        if (prefab.GetComponentsInChildren<Camera>(true).Length != 1)
            throw new InvalidDataException("演出包需要一台取景相机");
        var audio = prefab.GetComponentsInChildren<AudioSource>(true);
        if (audio.Length > 1 || audio.Length == 1 && (audio[0].gameObject != prefab || !audio[0].enabled ||
            audio[0].clip == null || audio[0].clip.loadType != AudioClipLoadType.DecompressOnLoad))
            throw new InvalidDataException("音轨应为根节点上的单个 AudioSource，音频导入模式为 Decompress On Load");

        var performers = new HashSet<Animator>();
        var director = directors[0];
        foreach (var track in timeline.GetOutputTracks())
        {
            if (track.mutedInHierarchy) continue;
            var binding = director.GetGenericBinding(track);
            if (track is AnimationTrack animation)
            {
                var animator = binding is GameObject node ? node.GetComponent<Animator>() : binding as Animator;
                if (animator == null || !animator.enabled || !animator.transform.IsChildOf(prefab.transform))
                    throw new InvalidDataException("动画轨道缺少内部 Animator 绑定：" + track.name);
                ValidateAnimation(animation);
                if (animator.gameObject != prefab && animator.GetComponentInChildren<Renderer>(true) != null)
                    performers.Add(animator);
            }
            else if (track is not ActivationTrack || binding is not GameObject target ||
                target == prefab || !target.transform.IsChildOf(prefab.transform))
            {
                throw new InvalidDataException("轨道类型或绑定无效：" + track.name);
            }
        }
        if (performers.Count < 2) throw new InvalidDataException("演出包需要至少两个独立的角色 Animator 轨道");
        return performers.Count;
    }

    static void ValidateAnimation(AnimationTrack track)
    {
        foreach (var clip in track.GetClips())
            if (clip.asset is not AnimationPlayableAsset asset || asset.clip == null)
                throw new InvalidDataException("动画轨道缺少动作片段：" + track.name);
        foreach (var child in track.GetChildTracks())
        {
            if (child is not AnimationTrack layer) throw new InvalidDataException("动画子轨道无效：" + child.name);
            ValidateAnimation(layer);
        }
    }

    internal bool Prepare()
    {
        if (_audio != null && _audio.loadState != AudioDataLoadState.Loaded)
        {
            if (_audio.loadState == AudioDataLoadState.Failed) throw new InvalidDataException("演出音轨解码失败");
            return false;
        }
        _host.SetActive(true);
        _director.RebuildGraph();
        if (!_director.playableGraph.IsValid()) throw new InvalidDataException("演出 Timeline 无法启动");
        Evaluate(0d);
        Ready = true;
        return true;
    }

    void Evaluate(double time)
    {
        Time = time;
        // Keep the final complete sample when the audio continues past the Timeline.
        _director.time = Math.Min(time, Math.Max(0d, _timelineDuration - 1e-7d));
        _director.Evaluate();
    }

    internal void Tick()
    {
        if (Paused) return;
        Evaluate(Math.Min(_transport.Time, Duration));
        if (Time >= Duration) Pause();
    }

    internal void Pause()
    {
        _transport.Pause();
        Paused = true;
    }

    internal void Seek(double seconds, bool resume)
    {
        Pause();
        Evaluate(seconds);
        if (resume && seconds < Duration) Play();
    }

    internal void Play()
    {
        if (Time >= Duration) Evaluate(0d);
        _transport.Play(Time);
        Paused = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Pause();
        if (_director != null) _director.Stop();
        if (_host != null)
        {
            _host.SetActive(false);
            Object.Destroy(_host);
        }
        if (_bundle != null) _bundle.Unload(true);
    }
}
