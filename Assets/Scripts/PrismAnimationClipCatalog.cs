using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

// Generated offline from the installed game's serialized clip bindings.
// Browsing the list must never deserialize thousands of AssetBundles.
public static class PrismAnimationClipCatalog
{
    public sealed class Clip
    {
        public string Bundle, Name, Role, Address, BodyAsset, Cab;
        public long PathId;
        public float Length;
        public bool IsHumanoid => Role == "Humanoid" && Length > .05f && !float.IsInfinity(Length) && !float.IsNaN(Length);
        // SD clips are humanoid too, but authored for the game's separate
        // SD_Body_00Avatar, not the normal-proportion viewer character.
        public bool IsSDMotion => IsSDMotionName(Name);
        public string Identity => Cab + "|" + PathId.ToString(CultureInfo.InvariantCulture);
    }

    public static bool IsSDMotionName(string name) =>
        PrismBodyAnimationCatalog.MotionName(name ?? "").StartsWith("MotSD_", StringComparison.OrdinalIgnoreCase);

    public sealed class Snapshot
    {
        public readonly List<Clip> Clips = new();
        readonly Dictionary<string, Clip> bySource = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Clip> byBody = new(StringComparer.OrdinalIgnoreCase);
        public Clip Find(string bundle, string name) => bySource.TryGetValue(Key(bundle, name), out var value) ? value : null;
        public void Add(Clip clip)
        {
            Clips.Add(clip); bySource[Key(clip.Bundle, clip.Name)] = clip;
            if (!string.IsNullOrEmpty(clip.BodyAsset)) byBody[clip.Bundle + "|" + Path.GetFileName(clip.BodyAsset)] = clip;
        }
        public Clip FindBody(string sourceBundle, string bodyAsset) => byBody.TryGetValue(sourceBundle + "|" + Path.GetFileName(bodyAsset), out var value) ? value : null;
    }

    static string Key(string bundle, string name) => bundle + "|" + PrismBodyAnimationCatalog.MotionName(name);
    static string loadedPath;
    static Task<Snapshot> loadTask;
    public static Clip FindReadyBodyReference(string sourceBundle, string bodyAsset) =>
        loadTask != null && loadTask.Status == TaskStatus.RanToCompletion ? loadTask.Result.FindBody(sourceBundle, bodyAsset) : null;
    public static Task<Snapshot> BeginLoad(string path)
    {
        if (loadTask == null || loadedPath != path)
        { loadedPath = path; loadTask = Task.Run(() => Read(path)); }
        return loadTask;
    }

    public static Snapshot Read(string path)
    {
        var snapshot = new Snapshot();
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith("bundle\t", StringComparison.Ordinal) || line.StartsWith("#", StringComparison.Ordinal)) continue;
            var c = line.Split('\t');
            if (c.Length < 8 || string.IsNullOrEmpty(c[0]) || string.IsNullOrEmpty(c[1]) || string.IsNullOrEmpty(c[7]) ||
                !float.TryParse(c[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var length) ||
                !long.TryParse(c[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pathId)) continue;
            snapshot.Add(new Clip { Bundle = c[0], Name = c[1], Role = c[2], Length = length,
                PathId = pathId, Address = c[5], BodyAsset = c[6], Cab = c[7] });
        }
        return snapshot;
    }
}
