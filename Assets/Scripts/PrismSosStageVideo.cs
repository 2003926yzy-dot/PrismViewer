using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.Video;
using Object = UnityEngine.Object;

// The MP4 is a playback representation of the four verified game VP9 clips.
// Stage visibility still belongs to the original two screen bindings, not to
// the black edit intervals carried by the shared decoder clock.
internal sealed class PrismSosStageVideo : IDisposable
{
    const int FramesPerSecond = 30, FrameCount = 3705;
    internal const double EndTime = FrameCount / (double)FramesPerSecond;
    internal const double FirstVideoTime = 548d / FramesPerSecond;
    internal const string FileName = "sos-stage-screen.mp4";
    internal enum Surface { None, A, B }
    internal static IReadOnlyList<(int Frame, Surface Screen)> ScreenChanges { get; } =
        Array.AsReadOnly(new[] { (0, Surface.None), (548, Surface.A), (668, Surface.B),
            (1896, Surface.A), (1926, Surface.None), (2310, Surface.A), (2430, Surface.B),
            (3615, Surface.A), (FrameCount, Surface.None) });

    readonly Renderer _a, _b;
    readonly bool _enabledA, _enabledB;
    readonly Material _originalA, _originalB, _material;
    readonly GameObject _host;
    readonly VideoPlayer _player;
    long _seekingFrame = -1;
    double _seekDeadline;
    internal string Error { get; private set; }
    internal bool Ready => _player != null && _player.isPrepared;
    internal long DisplayedFrame => _player.frame;
    internal Surface ActiveSurface { get; private set; }

    internal PrismSosStageVideo(Transform stage)
    {
        var path = Path.Combine(Application.streamingAssetsPath, "PrismData", FileName);
        if (!File.Exists(path)) throw new FileNotFoundException("缺少从 C 盘游戏资源转换的《SOS》台屏文件", path);
        _a = RequireScreen(stage, PrismSosStageScreen.MovieAPath);
        _b = RequireScreen(stage, PrismSosStageScreen.MovieBPath);
        _originalA = _a.sharedMaterial;
        _originalB = _b.sharedMaterial;
        _enabledA = _a.enabled;
        _enabledB = _b.enabled;
        var shader = PrismShaderBootstrap.ScenePreviewShader;
        if (shader == null || !shader.isSupported) throw new InvalidOperationException("台屏预览着色器不可用");
        _material = new Material(shader) { name = "SosStageScreenVideo", renderQueue = 2110, color = Color.white };
        _host = new GameObject("PrismSosStageVideo");
        _host.transform.SetParent(stage, false);
        _player = _host.AddComponent<VideoPlayer>();
        _player.playOnAwake = false;
        _player.renderMode = VideoRenderMode.APIOnly;
        _player.source = VideoSource.Url;
        _player.url = new Uri(path).AbsoluteUri;
        _player.audioOutputMode = VideoAudioOutputMode.None;
        _player.waitForFirstFrame = true;
        _player.skipOnDrop = true;
        _player.timeReference = VideoTimeReference.ExternalTime;
        _player.prepareCompleted += CheckMedia;
        _player.errorReceived += RecordError;
        _player.frameReady += FinishTimelineSeek;
    }

    static Renderer RequireScreen(Transform stage, string path)
    {
        var go = stage.Find(path);
        if (go == null || go.gameObject.activeSelf || !go.TryGetComponent<MeshRenderer>(out var renderer) ||
            renderer.sharedMaterials.Length != 1 || renderer.sharedMaterial == null ||
            !go.TryGetComponent<MeshFilter>(out var filter) || filter.sharedMesh == null)
            throw new InvalidOperationException("原舞台视频面片及其关闭状态未通过验证：" + path);
        return renderer;
    }

    void CheckMedia(VideoPlayer vp)
    {
        if (vp.frameCount != FrameCount || Math.Abs(vp.frameRate - FramesPerSecond) > .001 ||
            vp.width != 1536 || vp.height != 936)
            Error = $"台屏文件与原时间轴不匹配：{vp.width}×{vp.height}, {vp.frameCount} 帧, {vp.frameRate} fps";
    }

    void RecordError(VideoPlayer _, string message) => Error = message;

    internal void Prepare() => _player.Prepare();

    internal void Play(double seconds)
    {
        _player.externalReferenceTime = seconds;
        if (seconds < EndTime) _player.Play();
    }

    internal void Pause() => _player.Pause();
    void FinishTimelineSeek(VideoPlayer player, long frame)
    {
        if (frame != _seekingFrame) return;
        _seekingFrame = -1;
        player.sendFrameReadyEvents = false;
    }

    internal bool ApplyPaused(double seconds, bool scrubbing)
    {
        var interval = GetScreenInterval(seconds);
        var surface = ScreenChanges[interval].Screen;
        var frame = Math.Min(FrameCount - 1, (long)Math.Floor(seconds * FramesPerSecond + 1e-7));
        var displayed = _player.frame;
        var hasFrame = displayed >= 0 && _player.texture != null;
        var seeking = _seekingFrame >= 0;
        var needsFrame = seconds < EndTime && (!scrubbing || surface != Surface.None);
        var synchronized = !seeking && (!needsFrame || hasFrame && displayed == frame);
        // Keep one decoder seek in flight. A changing drag target replaces the
        // next request and can show the latest frame from its own video interval.
        var sameInterval = scrubbing && surface != Surface.None && hasFrame &&
            GetScreenInterval(displayed / (double)FramesPerSecond) == interval &&
            (!seeking || GetScreenInterval(_seekingFrame / (double)FramesPerSecond) == interval);
        var visible = synchronized || sameInterval ? surface : Surface.None;
        if (visible != Surface.None) BindTexture();
        SetSurface(visible);

        if (synchronized) return true;
        if (seeking)
        {
            if (Time.realtimeSinceStartupAsDouble >= _seekDeadline)
                Error = $"等待台屏第 {_seekingFrame} 帧超时";
            return false;
        }
        if (!_player.canSetTime) { Error = "台屏解码器不支持按帧定位"; return false; }
        _seekingFrame = frame;
        _seekDeadline = Time.realtimeSinceStartupAsDouble + 5d;
        _player.externalReferenceTime = seconds;
        _player.sendFrameReadyEvents = true;
        _player.frame = frame;
        return false;
    }

    static int GetScreenInterval(double seconds)
    {
        for (var i = ScreenChanges.Count - 1; i > 0; i--)
            if (seconds >= ScreenChangeTime(i))
                return i;
        return 0;
    }

    internal static Surface GetSurface(double seconds) => ScreenChanges[GetScreenInterval(seconds)].Screen;

    internal static double ScreenChangeTime(int index) => ScreenChanges[index].Frame / (double)FramesPerSecond;

    internal void Apply(double seconds)
    {
        _player.externalReferenceTime = seconds;
        var surface = GetSurface(seconds);
        var texture = _player.texture;
        if (surface != Surface.None && (texture == null || _player.frame < 0))
        {
            Error = "台屏解码器未能在首段前输出画面";
            return;
        }
        BindTexture();
        SetSurface(surface);
    }

    void BindTexture()
    {
        var texture = _player.texture;
        if (texture != null && _material.mainTexture != texture) _material.mainTexture = texture;
    }

    void SetSurface(Surface surface)
    {
        if (surface == ActiveSurface) return;
        if (_a.gameObject.activeSelf) _a.gameObject.SetActive(false);
        if (_b.gameObject.activeSelf) _b.gameObject.SetActive(false);
        var visible = surface == Surface.A ? _a : surface == Surface.B ? _b : null;
        if (visible != null)
        {
            visible.sharedMaterial = _material;
            visible.enabled = true;
            visible.gameObject.SetActive(true);
        }
        ActiveSurface = surface;
    }

    public void Dispose()
    {
        // Detach the decoded texture before stopping the decoder, which owns
        // its native surface. The stage may still render in this frame.
        Restore(_a, _originalA, _enabledA);
        Restore(_b, _originalB, _enabledB);
        if (_material != null) _material.mainTexture = null;
        if (_player != null)
        {
            _player.errorReceived -= RecordError;
            _player.prepareCompleted -= CheckMedia;
            _player.frameReady -= FinishTimelineSeek;
            _player.Stop();
        }
        if (_host != null) Object.Destroy(_host);
        if (_material != null) Object.Destroy(_material);
    }

    static void Restore(Renderer renderer, Material material, bool enabled)
    {
        if (renderer == null) return;
        renderer.gameObject.SetActive(false);
        renderer.enabled = enabled;
        renderer.sharedMaterial = material;
    }
}
