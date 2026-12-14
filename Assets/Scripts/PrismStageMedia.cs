using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Debug = UnityEngine.Debug;

// One cancellable preparation per preview. Only Unity reads the game bundles.
// The worker receives verified movie payloads in an isolated temporary directory.
internal sealed class PrismStageMedia : IDisposable
{
    [Serializable] internal sealed class Movie
    {
        public string bundle, address, sha256;
        public int frames;
    }

    [Serializable] sealed class Index { public Movie[] sources, sos; }
    static Index _index;
    static Index Catalog => _index ??= JsonUtility.FromJson<Index>(File.ReadAllText(
        Path.Combine(PrismStageVideoCatalog.DirectoryPath, "prism_stage_media.json")));
    internal static string Cache => Path.Combine(Application.persistentDataPath, "StageVideo", "v1");
    internal static string SosFile => Path.Combine(Cache, PrismSosStageVideo.FileName);
    readonly CancellationTokenSource _cancel = new();
    readonly PrismCoroutineBatch _batch;
    volatile int _done;
    Task _work;
    internal Exception Error => _batch.Error;

    internal static Movie Source(PrismStageVideoCatalog.Clip clip)
    {
        var movie = Array.Find(Catalog.sources, m => m.sha256 + ".mp4" == clip.file);
        if (movie == null || movie.frames != clip.frames || clip.fps != 30)
            throw new InvalidDataException("台屏索引与舞台不匹配：" + clip.title);
        return movie;
    }

    internal PrismStageMedia(PrismStageVideoCatalog.Stage stage, Action<string> status)
    {
        _batch = new PrismCoroutineBatch(new[] { Prepare(stage, status) }, 1);
    }

    internal IEnumerator Run() => _batch.Run();

    IEnumerator Prepare(PrismStageVideoCatalog.Stage stage, Action<string> status)
    {
        bool sos = stage == null;
        var sources = sos ? Catalog.sos : stage.clips.Select(Source).Distinct().ToArray();
        if (sources.Length == 0 || (sos && sources.Length != 4) || sources.Any(m => m.frames <= 0 ||
            !Regex.IsMatch(m.bundle ?? "", @"\A[A-Z2-7]{26}\z") ||
            !Regex.IsMatch(m.sha256 ?? "", @"\A[a-f0-9]{64}\z") || string.IsNullOrEmpty(m.address)))
            throw new InvalidDataException("台屏视频来源索引不完整");
        var cache = Cache;
        var outputs = sos ? new[] { SosFile } : sources.Select(m => Path.Combine(cache, m.sha256 + ".mp4")).ToArray();
        var token = _cancel.Token;
        status("正在检查台屏缓存…");
        var lookup = Task.Run(() => outputs.Select(IsCached).ToArray(), token);
        _work = lookup;
        while (!lookup.IsCompleted) yield return null;
        var cached = lookup.GetAwaiter().GetResult();
        Debug.Log($"[StageMedia] {stage?.address ?? "SOS"} cache={cached.Count(v => v)}/{cached.Length}");
        if (cached.All(v => v)) yield break;
        if (!sos) sources = sources.Where((_, i) => !cached[i]).ToArray();
        outputs = outputs.Where((_, i) => !cached[i]).ToArray();

        var worker = Path.Combine(Application.streamingAssetsPath, "PrismTools", "StageMedia", "StageMedia.exe");
        if (!File.Exists(worker)) throw new FileNotFoundException("缺少台屏转换工具，请完整解压 Windows 版", worker);
        var manager = BundleManager.Instance;
        var payloads = new byte[sources.Length][];
        for (int i = 0; i < sources.Length; i++)
        {
            var movie = sources[i];
            status($"正在读取游戏台屏 {i + 1}/{sources.Length}…");
            AssetBundle bundle = null;
            try
            {
                yield return manager.LoadOnlyAsync(movie.bundle, value => bundle = value);
                if (bundle == null) throw new FileNotFoundException("请先在游戏内下载该曲目的资源：" + movie.address);
                var request = bundle.LoadAssetAsync<TextAsset>(movie.address);
                yield return request;
                if (request.asset is not TextAsset asset)
                    throw new InvalidDataException("游戏中未找到台屏视频：" + movie.address);
                payloads[i] = asset.bytes;
            }
            finally { if (bundle != null) manager.Unload(movie.bundle); }
        }
        _work = Task.Run(() => ConvertMovies(worker, cache, sos, sources, payloads, outputs, token), token);
        int prior = -1;
        while (!_work.IsCompleted)
        {
            if (_done != prior)
            {
                prior = _done;
                status($"首次准备台屏视频 {Math.Min(prior + 1, outputs.Length)}/{outputs.Length}，完成后自动播放…");
            }
            yield return null;
        }
        _work.GetAwaiter().GetResult();
        Debug.Log($"[StageMedia] {stage?.address ?? "SOS"} converted={outputs.Length} fromGame={sources.Length}");
    }

    static string Digest(string file)
    {
        using var input = File.OpenRead(file);
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "");
    }

    static bool IsCached(string path) => File.Exists(path) && File.Exists(path + ".sha256") &&
        Digest(path) == File.ReadAllText(path + ".sha256");

    void ConvertMovies(string worker, string cache, bool sos, Movie[] sources, byte[][] payloads,
        string[] outputs, CancellationToken token)
    {
        var folder = Directory.CreateDirectory(Path.Combine(cache, "job-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            for (var i = 0; i < sources.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                File.WriteAllBytes(Path.Combine(folder, i + ".usm"), payloads[i]);
                payloads[i] = null;
            }
            using var process = new Process { StartInfo = new ProcessStartInfo {
                FileName = worker, WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                Arguments = (sos ? "sos " : "stage ") + string.Join(" ", sources.Select(m => m.sha256 + ":" + m.frames))
            }};
            process.OutputDataReceived += (_, line) => { if (int.TryParse(line.Data, out var count)) _done = count; };
            process.Start();
            process.BeginOutputReadLine();
            var errors = process.StandardError.ReadToEndAsync();
            using var stop = token.Register(() => process.StandardInput.Close());
            process.WaitForExit();
            token.ThrowIfCancellationRequested();
            var message = errors.GetAwaiter().GetResult().Trim();
            if (process.ExitCode != 0 || _done != outputs.Length)
            {
                Debug.LogError("[StageMedia] " + message);
                throw new InvalidDataException("台屏转换失败，请检查游戏资源和磁盘空间。" +
                    message.Split('\n').LastOrDefault(line => !line.StartsWith("[PYI-")));
            }
            for (var i = 0; i < outputs.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var file = Path.Combine(folder, i + ".mp4");
                var dest = outputs[i];
                if (new FileInfo(file).Length == 0) throw new InvalidDataException("台屏转换结果为空");
                File.WriteAllText(file + ".sha256", Digest(file));
                Publish(file, dest);
                Publish(file + ".sha256", dest + ".sha256");
            }
        }
        finally { Directory.Delete(folder, true); }
    }

    static void Publish(string file, string dest)
    {
        if (File.Exists(dest)) File.Replace(file, dest, null);
        else File.Move(file, dest);
    }

    public void Dispose()
    {
        _batch.Dispose();
        _cancel.Cancel();
        _cancel.Dispose();
        if (_work != null)
            _ = _work.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
    }
}
