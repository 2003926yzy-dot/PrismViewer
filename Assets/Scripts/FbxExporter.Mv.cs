using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public static partial class FbxExporter
{
    internal static IEnumerator ExportCatalogMvRoutine(CharacterLoader loader, bool includeAnimation, string outputFolder = null)
    {
        using var mv = loader.BeginCatalogMvExport(includeAnimation);
        var folder = Path.Combine(outputFolder ?? OutputFolder, "MV_" + SanitizeFileName(mv.Key));
        var routine = ExportCurrentModelRoutine(mv.Performer, folder, includeAnimation, mv);
        using var export = (IDisposable)routine;
        while (routine.MoveNext()) yield return routine.Current;
    }
}

internal sealed class PrismMvExport : IDisposable
{
    [Serializable] sealed class SceneData
    {
        public string stage, materials, audio;
        public float near, far;
        public int width, height;
        public List<Shot> shots = new();
        public List<Screen> screens = new();
        public List<StageLight> lights = new();
    }

    [Serializable] sealed class Shot
    {
        public double time;
        public int cut;
        public Vector3 position;
        public Quaternion rotation;
        public float fov;
        public bool performer;
    }

    [Serializable] sealed class Screen
    {
        public string mesh, movie;
        public double start, end, offset;
        public float fps;
        public bool loop;
        public List<double> ranges = new();
    }

    [Serializable] sealed class StageLight
    {
        public string name, type;
        public List<LightFrame> frames = new();
    }

    [Serializable] sealed class LightFrame
    {
        public double time;
        public Vector3 position;
        public Quaternion rotation;
        public Color color;
        public float intensity, angle;
    }

    readonly PrismSosOpeningMotion.Sequence _sequence;
    readonly PrismSosStageScreen _opening;
    readonly AudioClip _audio;
    readonly Action _restore;
    readonly bool _animate;
    readonly PrismMvCameraSettings _cameraSettings;
    readonly SceneData _data = new();
    readonly Dictionary<string, string> _screenNodes = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _movieFiles = new(StringComparer.OrdinalIgnoreCase);
    readonly Screen _openingScreen;
    readonly List<(Light Source, StageLight Track)> _lights = new();

    internal string Key { get; }
    internal GameObject Stage { get; }
    internal GameObject Performer { get; }
    internal double Duration { get; }

    internal PrismMvExport(string key, GameObject stage, GameObject performer, PrismMvStageCamera camera,
        PrismSosOpeningMotion.Sequence sequence, PrismSosStageScreen opening,
        PrismStageVideoCatalog.Stage solo, AudioClip audio, double duration, bool animate,
        PrismMvCameraSettings cameraSettings, Action restore)
    {
        Key = key;
        Stage = stage;
        Performer = performer;
        Duration = duration;
        _sequence = sequence;
        _opening = opening;
        _audio = audio;
        _animate = animate;
        _cameraSettings = cameraSettings;
        _restore = restore;
        _data.near = camera.Near;
        _data.far = camera.Far;
        _data.width = cameraSettings.Width;
        _data.height = cameraSettings.Height;
        foreach (var light in stage.GetComponentsInChildren<Light>())
        {
            if (!light.enabled || light.type is not (LightType.Directional or LightType.Point or LightType.Spot)) continue;
            var track = new StageLight { name = light.name, type = light.type.ToString() };
            _lights.Add((light, track));
            _data.lights.Add(track);
        }

        if (!animate)
        {
            var preview = Camera.main;
            _data.shots.Add(new Shot { position = preview.transform.position, rotation = preview.transform.rotation,
                fov = preview.fieldOfView, performer = true });
            CaptureLights(0d);
        }
        else if (solo != null)
        {
            foreach (var clip in solo.clips)
                AddMovie(clip.path, PrismStageVideoCatalog.MediaFile(clip), clip.start, clip.end, 0d, clip.fps, clip.loop);
        }
        else
        {
            var movie = Path.Combine(PrismStageVideoCatalog.DirectoryPath, PrismSosStageVideo.FileName);
            var changes = PrismSosStageVideo.ScreenChanges;
            for (var i = 0; i < changes.Count - 1; i++)
            {
                var (frame, screen) = changes[i];
                if (screen == PrismSosStageVideo.Surface.None) continue;
                var path = screen == PrismSosStageVideo.Surface.A ? PrismSosStageScreen.MovieAPath : PrismSosStageScreen.MovieBPath;
                AddMovie(path, movie, frame / 30d, changes[i + 1].Frame / 30d, frame / 30d, 30f, false);
            }
            _openingScreen = new Screen { mesh = RegisterScreen(PrismSosStageScreen.OpeningScreenPath) };
            _data.screens.Add(_openingScreen);
        }
    }

    string RegisterScreen(string path)
    {
        if (!_screenNodes.TryGetValue(path, out var name))
        {
            name = $"Prism_MV_Screen_{_screenNodes.Count + 1}";
            _screenNodes.Add(path, name);
        }
        return name;
    }

    void AddMovie(string path, string source, double start, double end, double offset, float fps, bool loop)
    {
        if (!_movieFiles.TryGetValue(source, out var filename))
        {
            filename = $"Screen_{_movieFiles.Count + 1}.mp4";
            _movieFiles.Add(source, filename);
        }
        _data.screens.Add(new Screen { mesh = RegisterScreen(path), movie = filename,
            start = start, end = end, offset = offset, fps = fps, loop = loop });
    }

    internal void PrepareStage(GameObject copy)
    {
        foreach (var (path, name) in _screenNodes)
        {
            var node = PrismStageVideoSession.FindUnique(copy.transform, path);
            node.name = name;
            node.gameObject.SetActive(true);
            node.GetComponent<Renderer>().enabled = true;
        }
    }

    internal void CaptureFrame(double time)
    {
        var sample = _sequence.Evaluate(time);
        _data.shots.Add(new Shot { time = time, cut = _sequence.Index, position = sample.Position,
            rotation = sample.Rotation, fov = _cameraSettings.FieldOfView(sample.FieldOfView),
            performer = _sequence.PerformerVisible(time) });
        if (_openingScreen != null)
        {
            var visible = _opening.OpeningVisible(time) && PrismSosStageVideo.GetSurface(time) == PrismSosStageVideo.Surface.None;
            if (visible != (_openingScreen.ranges.Count % 2 != 0)) _openingScreen.ranges.Add(time);
        }
        _opening?.ApplyExportLight(time);
        CaptureLights(time);
    }

    void CaptureLights(double time)
    {
        foreach (var (source, track) in _lights)
        {
            var t = source.transform;
            track.frames.Add(new LightFrame { time = time, position = t.position, rotation = t.rotation,
                color = source.color, intensity = source.intensity, angle = source.spotAngle });
        }
    }

    internal IEnumerator WriteManifest(string path, string stagePath, string materialsPath, string outputFolder)
    {
        if (_data.shots.Count == 0) throw new InvalidOperationException("MV 未采集到镜头");
        if (_openingScreen != null && _openingScreen.ranges.Count % 2 != 0)
            _openingScreen.ranges.Add(Duration);
        if (_animate)
        {
            var media = Path.Combine(outputFolder, "Media");
            Directory.CreateDirectory(media);
            _data.audio = Path.Combine(media, "Live.wav");
            foreach (var step in WriteAudio(_audio, _data.audio)) yield return step;
            foreach (var (source, filename) in _movieFiles)
            {
                var target = Path.Combine(media, filename);
                var copy = System.Threading.Tasks.Task.Run(() => File.Copy(source, target, overwrite: true));
                while (!copy.IsCompleted) yield return null;
                copy.GetAwaiter().GetResult();
            }
        }
        _data.stage = stagePath;
        _data.materials = materialsPath;
        File.WriteAllText(path, JsonUtility.ToJson(_data));
    }

    internal static IEnumerable WriteAudio(AudioClip clip, string path)
    {
        using var writer = new BinaryWriter(File.Create(path));
        var block = clip.channels * sizeof(short);
        var bytes = checked(clip.samples * block);
        writer.Write(0x46464952); // RIFF
        writer.Write(36 + bytes);
        writer.Write(0x45564157); // WAVE
        writer.Write(0x20746d66); // fmt
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)clip.channels);
        writer.Write(clip.frequency);
        writer.Write(clip.frequency * block);
        writer.Write((short)block);
        writer.Write((short)16);
        writer.Write(0x61746164); // data
        writer.Write(bytes);
        const int Frames = 16384;
        var samples = new float[Frames * clip.channels];
        for (var frame = 0; frame < clip.samples; frame += Frames)
        {
            if (!clip.GetData(samples, frame)) throw new InvalidDataException("无法从 Live 读取 PCM 音轨");
            var count = Math.Min(Frames, clip.samples - frame) * clip.channels;
            for (var i = 0; i < count; i++) writer.Write((short)Mathf.RoundToInt(Mathf.Clamp(samples[i], -1f, 1f) * 32767f));
            yield return null;
        }
    }

    public void Dispose() => _restore();
}
