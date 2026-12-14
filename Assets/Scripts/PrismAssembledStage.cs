using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

internal static class PrismAssembledStage
{
    internal const string Bundle = "KNJPYMBD4CSG547ALNPXKOOK6A";
    internal const string FileName = "stage_001950.prefab";
    internal const int MeshSlots = 921;
    internal sealed class Record
    {
        public string Stage, Kind, Bundle, Address, Root, Status;
        public int Meshes;
        public string File => Path.GetFileName(Address);
        public bool IsUnity => Kind == "unity";
        public bool Available => Status == "verified";
        public CharacterDatabase.BundleEntry Entry => new()
        {
            file = Bundle,
            containers = new List<string> { Address }
        };
    }

    static Record[] _catalog;
    static Dictionary<string, Record> _byBundle;
    internal static Record[] Catalog => _catalog ??= ReadCatalog();

    static Record[] ReadCatalog()
    {
        var path = Path.Combine(Application.streamingAssetsPath, "PrismData", "prism_assembled_stage_catalog.tsv");
        var records = new List<Record>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line) || line[0] == '#') continue;
            var c = line.Split('\t');
            if (c.Length != 7 || !int.TryParse(c[5], NumberStyles.None, CultureInfo.InvariantCulture, out var meshes) ||
                !seen.Add(c[2]) || (c[1] != "unity" && c[1] != "prefab") ||
                (c[6] == "verified" && (c[4].Length == 0 || meshes <= 0)))
                throw new InvalidDataException("Invalid assembly catalog row: " + line);
            records.Add(new Record { Stage = c[0], Kind = c[1], Bundle = c[2], Address = c[3], Root = c[4], Meshes = meshes, Status = c[6] });
        }
        foreach (var video in PrismStageVideoCatalog.Rows)
            if (video.Available && seen.Add(video.bundle))
                records.Add(new Record { Stage = video.stage, Kind = "unity", Bundle = video.bundle, Address = video.address,
                    Root = video.root, Meshes = video.meshes, Status = "verified" });
        records = records.OrderBy(r => r.Stage, StringComparer.Ordinal).ToList();
        _byBundle = records.ToDictionary(e => e.Bundle, StringComparer.OrdinalIgnoreCase);
        return records.ToArray();
    }

    // Exact direct child paths and serialized mesh slot counts in the original
    // Stage_001950 prefab, also present in 185_sankaf.unity. Some nodes reuse meshes.
    static readonly (string Node, int Slots)[] AuthoredParts = {
        ("Stage_005Prop_stairs", 8),
        ("Stage_005Center", 3),
        ("Stage_005SideL", 9),
        ("Stage_005Prop_floor_light_mainstage", 96),
        ("Stage_005Prop_trussA_low", 303),
        ("Stage_005Fence_01", 11),
        ("Stage_005Prop_floor_light_runway", 112),
        ("Stage_005Prop_speaker", 6),
        ("Stage_005MONITOR", 1),
        ("Stage_005Main", 9),
        ("Stage_005SideR", 9),
        ("Stage_005Dome", 20)
    };

    internal static Record Find(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null || string.IsNullOrEmpty(entry.BundleName)) return null;
        _ = Catalog;
        return _byBundle.TryGetValue(entry.BundleName, out var record) &&
               string.Equals(Path.GetFileName(CharacterDatabase.GetSceneContainerPath(entry)), record.File,
                   StringComparison.OrdinalIgnoreCase) ? record : null;
    }
    internal static bool Matches(CharacterDatabase.BundleEntry entry) => Find(entry)?.Available == true;
    internal static bool TryGet(CharacterDatabase.BundleEntry entry, out int meshes)
    {
        var record = Find(entry);
        meshes = record?.Meshes ?? 0;
        return record?.Available == true;
    }

    internal static void CheckHierarchy(GameObject root, string bundle, int expected)
    {
        if (bundle == Bundle)
            foreach (var (node, slots) in AuthoredParts)
            {
                var branch = root.transform.Find(node);
                var actual = branch == null ? 0 : CountMeshes(branch.gameObject);
                if (actual != slots)
                    throw new InvalidOperationException($"舞台部件 {node} 网格不完整（{actual}/{slots}）");
            }
        var total = CountMeshes(root);
        if (total != expected)
            throw new InvalidOperationException($"舞台网格不完整（{total}/{expected}）");
    }

    static int CountMeshes(GameObject root)
    {
        var count = 0;
        var separateSky = root.transform.Find(PrismStageSky.GeometryName);
        foreach (var filter in root.GetComponentsInChildren<MeshFilter>(true))
            if (filter.sharedMesh != null && (separateSky == null || !filter.transform.IsChildOf(separateSky))) count++;
        foreach (var renderer in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (renderer.sharedMesh != null && (separateSky == null || !renderer.transform.IsChildOf(separateSky))) count++;
        return count;
    }
}
