using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class PrismStageVideoCatalog
{
    [Serializable] internal sealed class Stage
    {
        public string stage, address, bundle, root, state, issue;
        public int meshes;
        public Clip[] clips;
        public Panel[] panels;
        public External[] external;
        internal bool Available => state == "verified" && meshes > 0 && clips != null && clips.Length != 0;
    }

    [Serializable] internal sealed class Clip
    {
        public string path, title, file;
        public double start, end, authoredEnd, fadeIn, fadeOut;
        public CurveKey[] fadeInKeys, fadeOutKeys;
        public bool loop;
        public int frames;
        public float fps;
    }

    [Serializable] internal sealed class CurveKey
    {
        public float time, value, inSlope, outSlope, inWeight, outWeight;
        public int weightedMode;
        internal Keyframe ToKeyframe() => new(time, value, inSlope, outSlope, inWeight, outWeight)
        { weightedMode = (WeightedMode)this.weightedMode };
    }

    [Serializable] internal sealed class Panel
    {
        public string path;
        public Window[] windows;
        public bool live;
    }

    [Serializable] internal sealed class Window { public double start, end; }
    [Serializable] internal sealed class External { public string path, child; }
    [Serializable] sealed class Catalog { public Stage[] stages; }

    internal const string FileName = "prism_stage_video_catalog.json";
    internal static string DirectoryPath => Path.Combine(Application.streamingAssetsPath, "PrismData");
    static Stage[] _rows;
    internal static Stage[] Rows => _rows ??= Read();

    internal static Stage Find(string bundle) => string.IsNullOrEmpty(bundle) ? null :
        Array.Find(Rows, stage => stage.bundle == bundle);

    internal static string MediaFile(Clip clip) => Path.Combine(DirectoryPath, "StageVideo", clip.file);

    internal static (Transform Source, string Name)[] ReadExternalScreens(string bundle, Scene scene)
    {
        var stage = Find(bundle);
        if (stage?.Available != true || stage.external == null || stage.external.Length == 0) return null;
        var roots = scene.GetRootGameObjects();
        var targets = new (Transform, string)[stage.external.Length];
        for (var i = 0; i < targets.Length; i++)
        {
            var item = stage.external[i];
            var segments = item.path.Split('/');
            if (segments.Length < 2 || string.IsNullOrEmpty(item.child) || item.child.Contains('/') ||
                targets.Take(i).Any(t => t.Item2 == item.child))
                throw new InvalidDataException("舞台外置台屏路径无效：" + item.path);
            var matches = Array.FindAll(roots, node => node.name == segments[0]);
            if (matches.Length != 1) throw new InvalidDataException("外置台屏的原场景根不唯一：" + item.path);
            var current = PrismStageVideoSession.FindUnique(matches[0].transform, string.Join("/", segments.Skip(1)));
            targets[i] = (current, item.child);
        }
        return targets;
    }

    internal static void AddExternalScreens(Transform stage, (Transform Source, string Name)[] screens)
    {
        if (screens == null) return;
        foreach (var (source, name) in screens)
        {
            if (stage.Find(name) != null) throw new InvalidDataException("舞台外置台屏名称重复：" + name);
            PrismStageSky.CopyWorldGeometry(stage, source, name, source.gameObject.activeSelf);
        }
    }

    static Stage[] Read()
    {
        var file = Path.Combine(DirectoryPath, FileName);
        try
        {
            var catalog = JsonUtility.FromJson<Catalog>(File.ReadAllText(file));
            if (catalog?.stages == null || catalog.stages.Select(s => s.bundle).Distinct().Count() != catalog.stages.Length)
                throw new InvalidDataException("舞台视频索引缺失或有重复项");
            return catalog.stages;
        }
        catch (Exception error)
        {
            // The static scene catalog remains usable, but the video index is
            // visibly unavailable rather than masquerading as an empty game.
            Error = "舞台视频索引无法读取：" + error.Message;
            Debug.LogError("[StageVideo] " + Error);
            return Array.Empty<Stage>();
        }
    }

    internal static string Error { get; private set; }
}
