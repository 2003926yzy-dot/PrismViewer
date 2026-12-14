using System;
using UnityEngine;

internal sealed class PrismLiveAudioTransport
{
    const double MaxClockRateCorrection = .05d;
    readonly AudioSource _source;
    double _startTime, _frameTime, _startDsp;
    double _audioBlock, _estimatedDsp, _lastRealtime;
    int _clockFrame = -1;
    bool _playing;

    internal PrismLiveAudioTransport(AudioSource source) => _source = source;

    internal double Time
    {
        get
        {
            // Sample once so the body, camera, and video agree within a frame.
            var frame = UnityEngine.Time.frameCount;
            if (!_playing || _clockFrame == frame) return _frameTime;
            _clockFrame = frame;
            var now = UnityEngine.Time.realtimeSinceStartupAsDouble;
            var elapsed = now - _lastRealtime;
            _lastRealtime = now;
            if (_source == null) return _frameTime += elapsed;

            var dsp = AudioSettings.dspTime;
            var estimate = _estimatedDsp + elapsed;
            // The mixer timestamp advances by a whole block. Allow the frame
            // clock to move within that block and correct genuine drift gradually.
            var error = Math.Clamp(estimate, dsp, dsp + _audioBlock) - estimate;
            var maxCorrection = elapsed * MaxClockRateCorrection;
            estimate += Math.Clamp(error, -maxCorrection, maxCorrection);
            // Stop advancing if the mixer actually stalls. Two blocks allow
            // for normal scheduling jitter without reading ahead indefinitely.
            _estimatedDsp = Math.Max(_estimatedDsp, Math.Min(estimate, dsp + 2d * _audioBlock));
            _frameTime = _startTime + Math.Max(0d, _estimatedDsp - _startDsp);
            return _frameTime;
        }
    }

    internal double AudibleTime => _source != null && _source.isPlaying
        ? _source.timeSamples / (double)_source.clip.frequency : -1d;

    internal void Play(double seconds)
    {
        _startTime = _frameTime = seconds;
        _clockFrame = -1;
        _lastRealtime = UnityEngine.Time.realtimeSinceStartupAsDouble;
        _playing = true;
        if (_source == null) return;
        var outputRate = AudioSettings.outputSampleRate;
        if (outputRate <= 0)
            throw new InvalidOperationException("Live 音频输出设备不可用");
        AudioSettings.GetDSPBufferSize(out var buffer, out _);
        _audioBlock = buffer / (double)outputRate;
        _estimatedDsp = AudioSettings.dspTime;
        _startDsp = _estimatedDsp + 2d * _audioBlock;
        var clip = _source.clip;
        var sample = Math.Round(seconds * clip.frequency);
        if (sample >= clip.samples) return;
        _source.timeSamples = (int)sample;
        _source.PlayScheduled(_startDsp);
    }

    internal void Pause()
    {
        _frameTime = Time;
        _playing = false;
        if (_source != null) _source.Stop();
    }
}
