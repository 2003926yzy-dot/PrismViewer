using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

// PRISM.BodyAnimationAsset.Load (native RVA 0x48BE250) lowercases the
// name, removes "_body", appends "_body.asset", then returns asset.clip.
// A similarly named standalone .anim is not necessarily the same motion.
public static class PrismBodyAnimationCatalog
{
    public sealed class Source
    {
        public CharacterDatabase.BundleEntry entry;
        public string container, clipName;
    }

    static List<CharacterDatabase.BundleEntry> indexedEntries;
    static readonly Dictionary<string, Source> sources = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> ambiguous = new(StringComparer.OrdinalIgnoreCase);

    public static string MotionName(string name)
    {
        name = Path.GetFileName((name ?? "").Replace('\\', '/')).Trim();
        if (name.EndsWith(".anim", StringComparison.OrdinalIgnoreCase)) name = name[..^5];
        if (name.EndsWith("_body.asset", StringComparison.OrdinalIgnoreCase)) name = name[..^11];
        return name;
    }

    public static Source Find(List<CharacterDatabase.BundleEntry> entries, string clipName)
    {
        if (entries == null) return null;
        if (!ReferenceEquals(indexedEntries, entries))
        {
            indexedEntries = entries; sources.Clear(); ambiguous.Clear();
            foreach (var entry in entries)
            {
                if (entry.containers == null) continue;
                foreach (var container in entry.containers)
                {
                    if (!container.EndsWith("_body.asset", StringComparison.OrdinalIgnoreCase)) continue;
                    var name = MotionName(container);
                    if (entry.assets == null || !entry.assets.Any(asset => asset.type == "MonoBehaviour" &&
                        string.Equals(asset.name, name + "_Body", StringComparison.OrdinalIgnoreCase))) continue;
                    if (sources.TryGetValue(name, out var previous) && previous.entry.BundleName != entry.BundleName)
                    { sources.Remove(name); ambiguous.Add(name); }
                    else if (!ambiguous.Contains(name)) sources[name] = new Source { entry = entry, container = container, clipName = name };
                }
            }
        }
        return sources.TryGetValue(MotionName(clipName), out var source) ? source : null;
    }

    public static bool IsBodySource(CharacterDatabase.BundleEntry entry) => entry?.containers != null &&
        entry.containers.Any(address => address.EndsWith("_body.asset", StringComparison.OrdinalIgnoreCase));

    public static bool TryLoadAuthoredClip(AssetBundle bundle, string clipName, out AnimationClip clip, string sourceBundle = null)
    {
        clip = null;
        if (bundle == null || bundle.isStreamedSceneAssetBundle) return false;
        var expected = MotionName(clipName).ToLowerInvariant().Replace("_body", "") + "_body.asset";
        foreach (var address in bundle.GetAllAssetNames())
        {
            if (!string.Equals(Path.GetFileName(address), expected, StringComparison.OrdinalIgnoreCase)) continue;
            var asset = bundle.LoadAsset<PRISM.BodyAnimationAsset>(address);
            if (asset != null && asset.clip != null) { clip = asset.clip; return true; }
            // Some current bundles use a MonoScript dependency absent from the
            // legacy dependency map. The offline catalog read this exact local
            // BodyAsset.clip PPtr, CAB and PathID. Accept only its UNIQUE exact
            // clip name; never substitute the first/similarly named animation.
            // Unity bundle.name is its asset address, not its physical CAB.
            // Use the logical ID that BundleManager actually opened.
            var verified = PrismAnimationClipCatalog.FindReadyBodyReference(sourceBundle, address);
            if (verified != null)
            {
                var matches = bundle.LoadAllAssets<AnimationClip>().Where(value => value != null && value.name == verified.Name).ToArray();
                if (matches.Length == 1 && matches[0].humanMotion == verified.IsHumanoid &&
                    Mathf.Abs(matches[0].length - verified.Length) < .05f)
                {
                    clip = matches[0];
                    Debug.Log($"[AnimPlayer] Verified BodyAsset PPtr fallback: cab={verified.Cab} pathID={verified.PathId} clip={verified.Name}");
                    return true;
                }
            }
            // A verified body asset without its clip must not silently pick a
            // different subasset as a replacement for the requested motion.
            Debug.LogWarning("[AnimPlayer] Authored BodyAnimationAsset has no resolved clip: " + address);
            return true;
        }
        return false;
    }
}
