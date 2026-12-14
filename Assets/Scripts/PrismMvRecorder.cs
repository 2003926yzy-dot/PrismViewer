using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using MagicaCloth2;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

internal sealed class PrismMvRecorder : MonoBehaviour
{
    internal const int FrameRate = PrismSosOpeningMotion.FrameRate;
    internal const float SimulationStep = 1f / FrameRate;
    const int MaxPixels = 3840 * 2160;
    const double FrameTimeout = 15d;

    CharacterLoader _loader;
    string _liveKey, _output, _partial, _muxed, _wave, _encoder;
    bool _busy, _capturing, _stop, _pendingReadback, _resumeIfCancelled;
    double _firstFrameTime, _audioDuration;
    int _lastFrame;
    int _armedFrame = -1;
    int _simulationFrame = -1;
    bool _ownsSimulationClock;
    double _armedTime;
    Exception _captureError;
    PrismCoroutineBatch _session;
    Process _encoderProcess;
    Task<string> _encoderErrors;
    byte[] _pixels;
    Task _write;
    int _writeFrame, _generation;
    bool _saved;

    internal PrismMvCameraSettings Settings { get; private set; }
    internal bool IsBusy => _busy;
    internal bool ControlsPlayback => _busy && !_stop;
    internal bool IsRecordingFrames => _capturing;
    internal bool UsesRecordingTarget => _capturing || _pendingReadback;
    internal bool IsSimulationFrame => _ownsSimulationClock && _simulationFrame == Time.frameCount;
    internal bool IsHoldingSimulation => _ownsSimulationClock && !IsSimulationFrame;
    internal int CapturedFrameCount => _lastFrame + 1;
    internal string Status { get; private set; }
    internal string LastVideo { get; private set; }
    internal string LastError { get; private set; }

    internal void Begin(CharacterLoader loader, string folder)
    {
        if (_busy) return;
        LastError = null;
        try
        {
            if (!loader.CanRecordMv || !SystemInfo.supportsAsyncGPUReadback)
                throw new InvalidOperationException("请选择已载入的 MV，当前图形设备须支持 GPU 读回");
            var settings = loader.MvCameraSettings;
            if (((settings.Width | settings.Height) & 1) != 0 || settings.Width > 4096 || settings.Height > 4096 ||
                settings.Width * settings.Height > MaxPixels)
                throw new InvalidOperationException("MP4 宽高须为偶数，单边不超过 4096，总像素不超过 4K UHD");
            _encoder = Path.Combine(Application.streamingAssetsPath, "PrismTools", "ffmpeg", "ffmpeg.exe");
            if (!File.Exists(_encoder)) throw new FileNotFoundException("缺少录制所需的 FFmpeg", _encoder);
            folder = Path.GetFullPath(folder);
            Directory.CreateDirectory(folder);
            var key = Path.GetFileNameWithoutExtension(loader.ActiveLiveKey);
            _output = Path.Combine(folder, $"{key}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.mp4");
            _wave = Path.Combine(Path.GetTempPath(), "PrismMv-" + Guid.NewGuid().ToString("N") + ".wav");
            _resumeIfCancelled = !loader.SosTimelinePaused || loader.SosTimelineResumeRequested;
            if (!loader.PauseForMvRecording()) throw new InvalidOperationException("无法暂停 MV 以准备录制");
            _loader = loader;
            _liveKey = loader.ActiveLiveKey;
            Settings = settings;
            _lastFrame = -1;
            _armedFrame = -1;
            _audioDuration = loader.LiveAudioDuration;
            _captureError = null;
            _stop = false;
            _saved = false;
            _busy = true;
            ++_generation;
            Status = "正在准备 MV 录制…";
            StartCoroutine(Run(loader.MvRecordingAudio));
        }
        catch (Exception ex) { ShowError(ex); }
    }

    internal void Stop()
    {
        if (!_busy || _stop) return;
        _stop = true;
        _capturing = false;
        _armedFrame = -1;
        if (_ownsSimulationClock) HoldSimulation();
        Status = "正在保存 MP4…";
    }

    bool OwnsLive => _loader != null && _loader.SosTimelineReady && _loader.ActiveLiveKey == _liveKey;
    bool CanContinue => !_stop && OwnsLive && _captureError == null;

    IEnumerator Run(AudioClip audio)
    {
        _session = new PrismCoroutineBatch(new[] { Capture(audio) }, concurrency: 1);
        yield return _session.Run();
        var error = _session.Error;
        _session.Dispose();
        _session = null;
        RenderPipelineManager.endContextRendering -= OnRendered;
        _capturing = false;
        _busy = false;
        try { ReleaseEncoder(); }
        catch (Exception cleanupError) { error ??= cleanupError; }
        if (!_saved && _resumeIfCancelled && OwnsLive && _loader.SosTimelinePaused)
            _loader.ToggleSosTimelinePause();
        if (error != null) ShowError(error);
        else if (!_saved) Status = "录制已取消";
        else
        {
            LastVideo = _output;
            Status = $"已保存 · {FrameRate} fps · " + Path.GetFileName(_output);
            Debug.Log($"[MvRecorder] Saved frames={CapturedFrameCount} rate={FrameRate} start={_firstFrameTime:F6} file={_output}");
        }
    }

    IEnumerator Capture(AudioClip audio)
    {
        var priorCaptureDelta = Time.captureDeltaTime;
        var priorFixedDelta = Time.fixedDeltaTime;
        var priorTimeScale = Time.timeScale;
        _ownsSimulationClock = true;
        MagicaManager.afterRenderingDelegate += FreezeAfterRenderedFrame;
        try
        {
            Time.captureDeltaTime = SimulationStep;
            Time.fixedDeltaTime = SimulationStep;
            HoldSimulation();
            if (audio != null)
                foreach (var step in PrismMvExport.WriteAudio(audio, _wave))
                {
                    if (!CanContinue) yield break;
                    yield return step;
                }
            if (!CanContinue) yield break;
            using (var stepping = new PrismCoroutineBatch(new[] { CaptureFrames() }, concurrency: 1))
            {
                yield return stepping.Run();
                _captureError ??= stepping.Error;
            }
        }
        finally
        {
            MagicaManager.afterRenderingDelegate -= FreezeAfterRenderedFrame;
            MagicaManager.ClearExternalClothStep();
            _ownsSimulationClock = false;
            Time.captureDeltaTime = priorCaptureDelta;
            Time.fixedDeltaTime = priorFixedDelta;
            Time.timeScale = priorTimeScale;
        }
        Stop();
        var deadline = Time.realtimeSinceStartupAsDouble + FrameTimeout;
        while ((_pendingReadback || !RetireWrittenFrame()) && _captureError == null && Time.realtimeSinceStartupAsDouble < deadline)
            yield return null;
        if (_pendingReadback || _write != null)
        {
            _pendingReadback = false;
            _captureError ??= new IOException("等待最后一帧写入超时");
        }
        if (_captureError != null)
        {
            if (_encoderProcess?.HasExited == true && _encoderErrors?.IsCompletedSuccessfully == true)
                throw new IOException("FFmpeg 录制提前结束 · " + _encoderErrors.Result.Trim(), _captureError);
            throw _captureError;
        }
        if (_encoderProcess != null)
        {
            _encoderProcess.StandardInput.BaseStream.Dispose();
            yield return FinishEncoding();
            var completedFile = _partial;
            if (_firstFrameTime < _audioDuration && File.Exists(_wave))
            {
                // The exact audio length becomes available after the last frame.
                _muxed = _partial + ".audio.mp4";
                var start = _firstFrameTime.ToString("F6", CultureInfo.InvariantCulture);
                var duration = (CapturedFrameCount / (double)FrameRate).ToString("F6", CultureInfo.InvariantCulture);
                var args = $"-i \"{_partial}\" -ss {start} -i \"{_wave}\" -map 0:v:0 -map 1:a:0 -c:v copy " +
                    $"-c:a aac -b:a 192k -af apad -t {duration} -movflags +faststart \"{_muxed}\"";
                StartEncoder(args, pipeInput: false);
                yield return FinishEncoding();
                completedFile = _muxed;
            }
            File.Move(completedFile, _output);
            _saved = true;
        }
        // Stopping may interrupt preparation of the following screen image.
        // Wait for the paused preview to settle back onto the last sampled time
        // before announcing completion and permitting an immediate scene change.
        deadline = Time.realtimeSinceStartupAsDouble + FrameTimeout;
        while (OwnsLive && _loader.SosTimelineVideoPending && Time.realtimeSinceStartupAsDouble < deadline)
            yield return null;
    }

    void HoldSimulation()
    {
        _simulationFrame = -1;
        Time.timeScale = 0f;
        MagicaManager.SetExternalClothStep(_simulationFrame, SimulationStep);
    }

    void FreezeAfterRenderedFrame()
    {
        if (IsSimulationFrame) HoldSimulation();
    }

    IEnumerator CaptureFrames()
    {
        var deadline = Time.realtimeSinceStartupAsDouble + FrameTimeout;
        while (CanContinue && _loader.MvRecordingPosePending)
        {
            if (Time.realtimeSinceStartupAsDouble >= deadline)
                throw new IOException("等待 MV 起始帧超时");
            yield return null;
        }
        if (!CanContinue) yield break;

        _firstFrameTime = _loader.SosVideoSeconds;
        var duration = _loader.LiveDuration;
        var frameCount = (int)Math.Ceiling((duration - _firstFrameTime) * FrameRate - 1e-8d);
        _capturing = true;
        RenderPipelineManager.endContextRendering += OnRendered;
        try
        {
            for (var frame = 0; frame < frameCount && CanContinue; frame++)
            {
                var time = _firstFrameTime + frame / (double)FrameRate;
                deadline = Time.realtimeSinceStartupAsDouble + FrameTimeout;
                while (CanContinue && !_loader.PrepareMvRecordingFrame(time))
                {
                    if (Time.realtimeSinceStartupAsDouble >= deadline)
                        throw new IOException($"等待台屏超时 · 第 {frame + 1} 帧");
                    yield return null;
                }
                if (!CanContinue) break;

                // Allow the normal physics loop to restore animated transforms,
                // sample the pose and solve on the next frame, in that order.
                _simulationFrame = Time.frameCount + 1;
                MagicaManager.SetExternalClothStep(_simulationFrame, SimulationStep);
                Time.timeScale = 1f;
                yield return null;
                if (!CanContinue) break;
                if (!IsSimulationFrame) throw new IOException("MV 物理帧与取样时钟不一致");
                _loader.SampleMvRecordingFrame(time);
                _armedTime = time;
                _armedFrame = frame;

                deadline = Time.realtimeSinceStartupAsDouble + FrameTimeout;
                while (CanContinue && (!RetireWrittenFrame() || _lastFrame < frame))
                {
                    if (Time.realtimeSinceStartupAsDouble >= deadline)
                        throw new IOException($"等待 MV 帧写入超时 · 第 {frame + 1} 帧");
                    yield return null;
                }
            }
        }
        finally
        {
            _armedFrame = -1;
            _capturing = false;
            RenderPipelineManager.endContextRendering -= OnRendered;
        }
    }

    void OnRendered(ScriptableRenderContext context, System.Collections.Generic.List<Camera> cameras)
    {
        if (!_capturing || _armedFrame < 0 || !IsSimulationFrame || !CanContinue || _loader.MvRecordingPosePending) return;
        var camera = Camera.main;
        var target = camera != null ? camera.targetTexture : null;
        if (target == null || !cameras.Contains(camera) || target.width != Settings.Width || target.height != Settings.Height) return;
        if (Math.Abs(_loader.SosVideoSeconds - _armedTime) > 1e-6d)
        {
            _captureError = new IOException("MV 相机画面与录制帧时间不一致");
            return;
        }
        var frame = _armedFrame;
        _armedFrame = -1;
        var owner = _generation;
        _pendingReadback = true;
        AsyncGPUReadback.Request(target, 0, TextureFormat.RGBA32, result => ReceiveFrame(result, frame, owner));
    }

    void ReceiveFrame(AsyncGPUReadbackRequest request, int frame, int owner)
    {
        if (this == null || owner != _generation || !_pendingReadback) return;
        _pendingReadback = false;
        if (request.hasError)
        {
            _captureError = new IOException("MV 相机画面读回失败");
            return;
        }
        var data = request.GetData<byte>();
        var byteCount = Settings.Width * Settings.Height * 4;
        if (data.Length != byteCount)
        {
            _captureError = new IOException("MV 录制帧的像素格式不匹配");
            return;
        }
        try
        {
            if (frame != _lastFrame + 1 || _write != null)
                throw new IOException($"录制帧未按顺序写入 · 第 {frame + 1} 帧");
            if (_encoderProcess == null)
            {
                _partial = _output + "." + Guid.NewGuid().ToString("N") + ".part.mp4";
                var args = $"-f rawvideo -pixel_format rgba -video_size {Settings.Width}x{Settings.Height} " +
                    $"-framerate {FrameRate} -i pipe:0 -an -vf vflip,scale=out_color_matrix=bt709 " +
                    "-c:v libx264 -preset veryfast -crf 18 -threads 4 -pix_fmt yuv420p " +
                    $"-colorspace bt709 -color_primaries bt709 -color_trc bt709 -movflags +faststart \"{_partial}\"";
                StartEncoder(args, pipeInput: true);
            }
            _pixels ??= new byte[byteCount];
            NativeArray<byte>.Copy(data, _pixels, byteCount);
            _writeFrame = frame;
            _write = _encoderProcess.StandardInput.BaseStream.WriteAsync(_pixels, 0, byteCount);
        }
        catch (Exception error) { _captureError = error; }
    }

    bool RetireWrittenFrame()
    {
        if (_write == null) return true;
        if (!_write.IsCompleted) return false;
        var write = _write;
        _write = null;
        try { write.GetAwaiter().GetResult(); }
        catch (Exception error) { _captureError = error; return true; }
        _lastFrame = _writeFrame;
        if (!_stop) Status = $"逐帧录制中 · {FrameRate} fps · {CapturedFrameCount / (double)FrameRate:F1} 秒";
        return true;
    }

    void StartEncoder(string arguments, bool pipeInput)
    {
        var command = new ProcessStartInfo(_encoder, "-hide_banner -loglevel error -nostdin -n " + arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = pipeInput, RedirectStandardError = true
        };
        _encoderProcess = Process.Start(command) ?? throw new IOException("FFmpeg 无法启动");
        _encoderErrors = _encoderProcess.StandardError.ReadToEndAsync();
    }

    IEnumerator FinishEncoding()
    {
        var deadline = Time.realtimeSinceStartupAsDouble + 60d;
        while (!_encoderProcess.HasExited || !_encoderErrors.IsCompleted)
        {
            if (Time.realtimeSinceStartupAsDouble >= deadline) throw new IOException("FFmpeg 保存超时");
            yield return null;
        }
        if (_encoderProcess.ExitCode != 0) throw new IOException("FFmpeg 保存失败 · " + _encoderErrors.GetAwaiter().GetResult().Trim());
        _encoderProcess.Dispose();
        _encoderProcess = null;
        _encoderErrors = null;
    }

    void ReleaseEncoder()
    {
        if (_encoderProcess != null)
        {
            using var process = _encoderProcess;
            _encoderProcess = null;
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { }
            process.WaitForExit(1000);
        }
        _write = null;
        _pixels = null;
        _encoderErrors = null;
        if (_partial != null) File.Delete(_partial);
        if (_muxed != null) File.Delete(_muxed);
        if (_wave != null) File.Delete(_wave);
        _partial = _muxed = _wave = null;
    }

    void ShowError(Exception error)
    {
        LastError = error.Message;
        Status = "录制失败 · " + LastError;
        Debug.LogError("[MvRecorder] " + error);
    }

    void OnDestroy()
    {
        RenderPipelineManager.endContextRendering -= OnRendered;
        _session?.Dispose();
        ReleaseEncoder();
    }
}
