using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Video;
using Object = UnityEngine.Object;

// One timeline clock and one native decoder per concurrently needed video.
// Prepare only current/upcoming clips; no other stage or movie is opened.
internal sealed class PrismStageVideoSession : IDisposable
{
    internal const string DecoderHostName = "PrismStageVideoDecoders";
    const double PreloadTime = 1.4, PrepareTimeout = 10, DisplayTimeout = 1;
    readonly PrismStageVideoCatalog.Stage _stage;
    readonly Dictionary<string, Screen> _screens = new(StringComparer.Ordinal);
    readonly List<(PrismStageVideoCatalog.Panel data, GameObject node, bool active)> _panels = new();
    readonly Dictionary<PrismStageVideoCatalog.Clip, Decoder> _decoders = new();
    readonly List<PrismStageVideoCatalog.Clip> _expired = new();
    readonly HashSet<Screen> _visible = new();
    readonly GameObject _host;
    readonly double _end, _prepareStarted;
    double _clockOrigin = -1;
    internal double TimeSeconds { get; private set; }
    internal int VisibleScreens => _visible.Count;
    internal string CurrentTitle { get; private set; }
    internal string Failure { get; private set; }
    internal bool IsFinished => TimeSeconds >= _end;

    sealed class Screen
    {
        internal Renderer Renderer;
        internal Material Original, Playing;
        internal bool WasActive, WasEnabled;
    }

    sealed class Decoder
    {
        internal VideoPlayer Player;
        internal bool Playing;
        internal string Error;
        internal AnimationCurve In, Out;
        internal long SeekingFrame = -1;
        internal double PrepareDeadline, SeekDeadline;
    }

    internal PrismStageVideoSession(GameObject root, PrismStageVideoCatalog.Stage stage)
    {
        _stage = stage;
        _prepareStarted = Time.realtimeSinceStartupAsDouble;
        var shader = PrismShaderBootstrap.ScenePreviewShader;
        if (shader == null || !shader.isSupported) throw new InvalidOperationException("台屏预览着色器不可用");
        try
        {
            foreach (var clip in stage.clips)
            {
                if (clip.frames < 1 || clip.fps <= 0 || !(clip.start >= 0 && clip.end > clip.start) ||
                    string.IsNullOrEmpty(clip.file) || clip.file.Length != 68 || Path.GetFileName(clip.file) != clip.file)
                    throw new InvalidDataException("舞台视频时间轴条目无效：" + clip.title);
                var file = PrismStageVideoCatalog.MediaFile(clip);
                if (!File.Exists(file)) throw new FileNotFoundException("未找到台屏转换文件：" + clip.title, file);
                _end = Math.Max(_end, clip.end);
                if (_screens.ContainsKey(clip.path)) continue;
                var node = FindUnique(root.transform, clip.path);
                // CriMana may assign the only material at playback time. The
                // serialized null material in that slot is normal for such a screen.
                var renderers = node.GetComponents<Renderer>();
                if (renderers.Length != 1 || renderers[0].sharedMaterials.Length != 1 || !HasVideoMesh(renderers[0]))
                    throw new InvalidOperationException("原游戏的单材质视频网格未解析：" + clip.path);
                var renderer = renderers[0];
                var current = renderer.sharedMaterial;
                var movie = new Material(shader) { name = "PrismStageVideo", color = Color.white, renderQueue = 2110 };
                _screens.Add(clip.path, new Screen { Renderer = renderer, Original = current, Playing = movie,
                    WasActive = node.gameObject.activeSelf, WasEnabled = renderer.enabled });
            }
            foreach (var panel in stage.panels ?? Array.Empty<PrismStageVideoCatalog.Panel>())
            {
                var node = FindUnique(root.transform, panel.path).gameObject;
                _panels.Add((panel, node, node.activeSelf));
            }
            _host = new GameObject(DecoderHostName);
            _host.transform.SetParent(root.transform, false);
        }
        catch { Dispose(); throw; }
    }

    static bool HasVideoMesh(Renderer renderer) => renderer switch
    {
        SkinnedMeshRenderer skinned => skinned.sharedMesh != null,
        MeshRenderer mesh => mesh.TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null,
        _ => false
    };

    internal static Transform FindUnique(Transform node, string path)
    {
        foreach (var part in path.Split('/'))
        {
            Transform match = null;
            foreach (Transform child in node)
            {
                if (child.name != part) continue;
                if (match != null) throw new InvalidDataException("舞台屏幕节点不唯一：" + path);
                match = child;
            }
            node = match != null ? match : throw new InvalidDataException("未找到舞台屏幕节点：" + path);
        }
        return node;
    }

    Decoder BeginPrepare(PrismStageVideoCatalog.Clip clip)
    {
        var child = new GameObject("Video");
        child.transform.SetParent(_host.transform, false);
        var vp = child.AddComponent<VideoPlayer>();
        var d = new Decoder { Player = vp,
            PrepareDeadline = Time.realtimeSinceStartupAsDouble + PrepareTimeout,
            In = clip.fadeIn > 0 ? new AnimationCurve(Array.ConvertAll(clip.fadeInKeys, key => key.ToKeyframe())) : null,
            Out = clip.fadeOut > 0 ? new AnimationCurve(Array.ConvertAll(clip.fadeOutKeys, key => key.ToKeyframe())) : null };
        vp.playOnAwake = false;
        vp.source = VideoSource.Url;
        vp.url = new Uri(PrismStageVideoCatalog.MediaFile(clip)).AbsoluteUri;
        vp.renderMode = VideoRenderMode.APIOnly;
        vp.audioOutputMode = VideoAudioOutputMode.None;
        vp.isLooping = clip.loop;
        vp.waitForFirstFrame = true;
        vp.skipOnDrop = true;
        vp.timeReference = VideoTimeReference.ExternalTime;
        vp.errorReceived += (_, err) => d.Error = err;
        vp.frameReady += (player, frame) =>
        {
            if (frame != d.SeekingFrame) return;
            d.SeekingFrame = -1;
            player.sendFrameReadyEvents = false;
        };
        vp.prepareCompleted += ready =>
        {
            if (ready.frameCount != (ulong)clip.frames || Math.Abs(ready.frameRate - clip.fps) > .01)
                d.Error = $"解码帧数或帧率和原文件不符：{ready.frameCount}/{ready.frameRate}";
        };
        vp.Prepare();
        return d;
    }

    internal void Tick()
    {
        if (Failure != null || IsFinished) return;
        var now = Time.realtimeSinceStartupAsDouble;
        if (_clockOrigin < 0d)
        {
            if (!ApplyExternal(0d, true))
            {
                if (now - _prepareStarted > PrepareTimeout) Failure ??= "原视频解码准备超时";
                return;
            }
            _clockOrigin = now;
        }
        ApplyExternal(Math.Min(_end, now - _clockOrigin), false);
    }

    internal bool ApplyExternal(double seconds, bool paused)
    {
        if (Failure != null) return false;
        var now = Time.realtimeSinceStartupAsDouble;
        var synchronized = true;
        foreach (var clip in _stage.clips)
        {
            if (clip.start > seconds + PreloadTime || clip.end <= seconds) continue;
            if (!_decoders.TryGetValue(clip, out var item))
                _decoders.Add(clip, item = BeginPrepare(clip));
            if (item.Error != null || !item.Player.isPrepared && now >= item.PrepareDeadline)
            {
                Failure = clip.title + "：" + (item.Error ?? "解码准备超时");
                return false;
            }
        }
        TimeSeconds = seconds;
        _visible.Clear();
        _expired.Clear();
        CurrentTitle = null;
        foreach (var pair in _decoders)
        {
            var clip = pair.Key;
            var item = pair.Value;
            if (seconds >= clip.end || clip.start > seconds + PreloadTime)
            {
                _expired.Add(clip);
                continue;
            }
            if (seconds < clip.start && item.Playing)
            {
                item.Player.Pause();
                item.Playing = false;
            }
            if (seconds < clip.start) continue;
            var local = seconds - clip.start;
            if (item.Player.isPrepared)
            {
                if (paused)
                {
                    var frame = VideoFrame(clip, local);
                    if (!SeekPaused(item, clip, frame, now))
                    {
                        synchronized = false;
                        continue;
                    }
                }
                else if (item.Playing)
                {
                    item.Player.externalReferenceTime = local;
                }
                else
                {
                    item.Player.timeReference = VideoTimeReference.ExternalTime;
                    item.Player.skipOnDrop = true;
                    item.Player.externalReferenceTime = local;
                    if (item.Player.frame != VideoFrame(clip, local) && local >= .1 && item.Player.canSetTime)
                        item.Player.frame = VideoFrame(clip, local);
                    item.Player.Play();
                    item.Playing = true;
                }
                var texture = item.Player.texture;
                if (texture != null && item.Player.frame >= 0)
                {
                    var screen = _screens[clip.path];
                    if (!_visible.Add(screen)) { Failure = "原时间轴有同一屏幕的交叠片段：" + clip.title; return false; }
                    if (screen.Playing.mainTexture != texture) screen.Playing.mainTexture = texture;
                    ApplyOpacity(screen.Playing, clip, item, seconds);
                    CurrentTitle ??= clip.title;
                    continue;
                }
            }
            synchronized = false;
            if (!paused && local >= DisplayTimeout) { Failure = "原屏幕没能在时间轴上输出：" + clip.title; return false; }
        }
        foreach (var screen in _screens.Values)
        {
            var show = _visible.Contains(screen);
            var node = screen.Renderer.gameObject;
            if (show && screen.Renderer.sharedMaterial != screen.Playing) screen.Renderer.sharedMaterial = screen.Playing;
            if (screen.Renderer.enabled != show) screen.Renderer.enabled = show;
            if (node.activeSelf != show) node.SetActive(show);
        }
        foreach (var (panel, node, _) in _panels)
        {
            var show = !panel.live && Array.Exists(panel.windows, window => window.start <= seconds && seconds < window.end);
            if (node.activeSelf != show) node.SetActive(show);
        }
        foreach (var screen in _visible)
            if (!screen.Renderer.gameObject.activeInHierarchy)
            { Failure = "原视频屏幕的父节点未激活：" + screen.Renderer.name; return false; }
        foreach (var clip in _expired)
        {
            DestroyDecoder(_decoders[clip]);
            _decoders.Remove(clip);
        }
        return synchronized;
    }

    static long VideoFrame(PrismStageVideoCatalog.Clip clip, double local)
    {
        var frame = (long)Math.Floor(local * clip.fps + 1e-7);
        return clip.loop ? frame % clip.frames : Math.Min(frame, clip.frames - 1);
    }

    bool SeekPaused(Decoder item, PrismStageVideoCatalog.Clip clip, long frame, double now)
    {
        if (item.SeekingFrame >= 0)
        {
            if (now >= item.SeekDeadline)
                Failure = $"台屏定位超时：{clip.title} · 目标帧 {item.SeekingFrame} · 当前帧 {item.Player.frame}";
            return false;
        }
        if (item.Playing)
        {
            item.Player.Pause();
            item.Playing = false;
        }
        if (item.Player.frame == frame && item.Player.texture != null) return true;
        if (!item.Player.canSetTime)
        {
            Failure = "台屏解码器无法定位：" + clip.title;
            return false;
        }
        item.SeekingFrame = frame;
        item.SeekDeadline = now + PrepareTimeout;
        item.Player.timeReference = VideoTimeReference.Freerun;
        item.Player.skipOnDrop = false;
        item.Player.sendFrameReadyEvents = true;
        item.Player.frame = frame;
        // Let Unity decode the requested frame even when this clip has never played.
        item.Player.Pause();
        return false;
    }

    static void ApplyOpacity(Material material, PrismStageVideoCatalog.Clip clip, Decoder decoder, double seconds)
    {
        var opacity = 1f;
        if (decoder.In != null && seconds < clip.start + clip.fadeIn)
            opacity *= decoder.In.Evaluate(Mathf.Clamp01((float)((seconds - clip.start) / clip.fadeIn)));
        if (decoder.Out != null && seconds >= clip.authoredEnd - clip.fadeOut)
            opacity *= decoder.Out.Evaluate(Mathf.Clamp01((float)(1 - (clip.authoredEnd - seconds) / clip.fadeOut)));
        opacity = Mathf.Clamp01(opacity);
        if (material.color.a == opacity) return;
        var opaque = opacity >= 1f;
        material.SetInt("_SceneSrcBlend", (int)(opaque ? BlendMode.One : BlendMode.SrcAlpha));
        material.SetInt("_SceneDstBlend", (int)(opaque ? BlendMode.Zero : BlendMode.OneMinusSrcAlpha));
        material.SetInt("_SceneZWrite", opaque ? 1 : 0);
        material.color = new Color(1, 1, 1, opacity);
    }

    static void DestroyDecoder(Decoder item)
    {
        if (item.Player == null) return;
        item.Player.Stop();
        item.Player.enabled = false;
        Object.Destroy(item.Player.gameObject);
    }

    public void Dispose()
    {
        foreach (var screen in _screens.Values)
        {
            if (screen.Renderer != null)
            {
                screen.Renderer.enabled = screen.WasEnabled;
                screen.Renderer.sharedMaterial = screen.Original;
                screen.Renderer.gameObject.SetActive(screen.WasActive);
            }
            if (screen.Playing != null) Object.Destroy(screen.Playing);
        }
        foreach (var (_, node, active) in _panels)
            if (node != null && node.activeSelf != active) node.SetActive(active);
        foreach (var item in _decoders.Values) DestroyDecoder(item);
        if (_host != null)
        {
            _host.SetActive(false);
            Object.Destroy(_host);
        }
        _decoders.Clear();
        _visible.Clear();
    }
}
