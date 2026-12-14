using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Object = UnityEngine.Object;

internal sealed class PrismLiveAudioSession : IDisposable
{
    const int Channels = 2;
    readonly PrismLiveCatalog.AudioSource _data;
    readonly CancellationTokenSource _cancel = new();
    Task<float[]> _decode;
    AudioClip _clip;
    UnityEngine.AudioSource _source;
    PrismLiveAudioTransport _transport;

    internal PrismLiveAudioSession(PrismLiveCatalog.AudioSource data, string downloadRoot, string installedRoot)
    {
        if (data == null || !Regex.IsMatch(data.file ?? "", @"\A[A-Z2-7]{26}\z") ||
            !Regex.IsMatch(data.sha256 ?? "", @"\A[a-f0-9]{64}\z") || data.size <= 0 || string.IsNullOrEmpty(data.cue) ||
            data.subsong <= 0 || data.sampleRate is < 8000 or > 192000 ||
            data.samples < data.sampleRate || data.Duration > 600d)
            throw new InvalidDataException("Live 音轨索引无效");
        _data = data;
        var root = data.root switch
        {
            "download" => downloadRoot,
            "installed" => installedRoot,
            _ => throw new InvalidDataException("Live 音轨缓存目录无效：" + data.root)
        };
        var file = Path.Combine(root, data.file[..2], data.file);
        var decoder = Path.Combine(Application.streamingAssetsPath, "PrismTools", "vgmstream", "vgmstream-cli.exe");
        var token = _cancel.Token;
        _cancel.CancelAfter(TimeSpan.FromSeconds(20));
        _decode = Task.Run(() => Decode(file, decoder, data, token), token);
    }

    internal bool Prepare(Transform parent)
    {
        if (_clip != null) return true;
        if (!_decode.IsCompleted) return false;
        if (AudioSettings.outputSampleRate <= 0) throw new InvalidOperationException("Live 音频输出设备不可用");
        var pcm = _decode.GetAwaiter().GetResult();
        _decode = null;
        _cancel.CancelAfter(Timeout.Infinite);
        _clip = AudioClip.Create(_data.cue, _data.samples, Channels, _data.sampleRate, false);
        if (!_clip.SetData(pcm, 0)) throw new InvalidOperationException("无法加载 Live 声音采样：" + _data.cue);
        var node = new GameObject("PrismLiveAudio");
        node.transform.SetParent(parent, false);
        _source = node.AddComponent<UnityEngine.AudioSource>();
        _source.clip = _clip;
        _source.playOnAwake = false;
        _source.spatialBlend = 0f;
        _transport = new PrismLiveAudioTransport(_source);
        return true;
    }

    internal double Time => _transport.Time;
    internal AudioClip Clip => _clip;
    internal double Duration => _data.Duration;
    internal double AudibleTime => _transport?.AudibleTime ?? -1d;

    internal void Play(double seconds) => _transport.Play(seconds);
    internal void Pause() => _transport.Pause();

    public void Dispose()
    {
        _cancel.Cancel();
        _cancel.Dispose();
        if (_decode != null)
            _ = _decode.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (_source != null)
        {
            _source.Stop();
            Object.Destroy(_source.gameObject);
        }
        if (_clip != null) Object.Destroy(_clip);
    }

    static float[] Decode(string file, string decoder, PrismLiveCatalog.AudioSource data, CancellationToken token)
    {
        using var bank = File.OpenRead(file);
        using var sha = SHA256.Create();
        if (bank.Length != data.size ||
            !string.Equals(BitConverter.ToString(sha.ComputeHash(bank)).Replace("-", ""), data.sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Live 音轨与本地索引不匹配：" + data.cue);
        token.ThrowIfCancellationRequested();

        // vgmstream uses the .acb extension to select its reader. Point to the
        // original hashed file with a temporary name and decode stdout in memory.
        var folder = Path.Combine(Path.GetTempPath(), "PrismLiveAudio-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var alias = Path.Combine(folder, "source.acb");
        try
        {
            if (!CreateHardLink(alias, file, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "无法为 Live 音轨创建临时读取链接");
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = decoder,
                Arguments = $"-i -p -W 1 -s {data.subsong} \"{alias}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            using var registration = token.Register(() => StopDecoder(process));
            var error = process.StandardError.ReadToEndAsync();
            try
            {
                using var reader = new BinaryReader(process.StandardOutput.BaseStream);
                var pcm = ReadPcm(reader, data, token);
                process.WaitForExit();
                token.ThrowIfCancellationRequested();
                if (process.ExitCode != 0) throw new InvalidDataException(error.GetAwaiter().GetResult());
                return pcm;
            }
            finally
            {
                StopDecoder(process);
                process.WaitForExit();
            }
        }
        finally
        {
            File.Delete(alias);
            Directory.Delete(folder);
        }
    }

    static float[] ReadPcm(BinaryReader reader, PrismLiveCatalog.AudioSource data, CancellationToken token)
    {
        var samples = checked(data.samples * Channels);
        var bytes = checked(samples * sizeof(short));
        // vgmstream -W 1 writes a stereo PCM16 RIFF stream.
        if (reader.ReadUInt32() != 0x46464952 || reader.ReadInt32() != bytes + 36 ||
            reader.ReadUInt32() != 0x45564157 || reader.ReadUInt32() != 0x20746d66 || reader.ReadInt32() != 16 ||
            reader.ReadInt16() != 1 || reader.ReadInt16() != Channels || reader.ReadInt32() != data.sampleRate ||
            reader.ReadInt32() != data.sampleRate * Channels * sizeof(short) ||
            reader.ReadInt16() != Channels * sizeof(short) || reader.ReadInt16() != 16 ||
            reader.ReadUInt32() != 0x61746164 || reader.ReadInt32() != bytes)
            throw new InvalidDataException("Live 解码采样与索引不匹配：" + data.cue);

        var pcm = new float[samples];
        var buffer = new byte[64 * 1024];
        for (var offset = 0; offset < bytes;)
        {
            token.ThrowIfCancellationRequested();
            var size = Math.Min(buffer.Length, bytes - offset);
            var used = 0;
            while (used < size)
            {
                var count = reader.Read(buffer, used, size - used);
                if (count == 0) throw new EndOfStreamException("Live 解码采样提前结束：" + data.cue);
                used += count;
            }
            for (var i = 0; i < size; i += sizeof(short))
                pcm[(offset + i) / sizeof(short)] = (short)(buffer[i] | buffer[i + 1] << 8) / 32768f;
            offset += size;
        }
        return pcm;
    }

    static void StopDecoder(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CreateHardLink(string newFile, string existingFile, IntPtr securityAttributes);
}
