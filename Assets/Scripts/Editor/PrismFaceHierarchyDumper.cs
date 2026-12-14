using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class PrismFaceHierarchyDumper
{
    const string OutputPath = @"C:\Users\Akuuus\Desktop\PrismViewer_logs\face_hierarchy_dump.txt";

    public static void DumpBatch()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OutputPath) ?? ".");
        var report = new StringBuilder(256 * 1024);
        report.AppendLine("PRISM face hierarchy dump");
        report.AppendLine("time=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));

        var bmGo = new GameObject("Dump_BundleManager");
        var bm = bmGo.AddComponent<BundleManager>();
        bm.bundleRoot = @"F:\1bundle_sorted\01_unity_bundle_fixed";
        bm.depMapPath = "PrismData/prism_dep_map.json";
        bm.WaitForDepMap(3000);

        var dbGo = new GameObject("Dump_CharacterDatabase");
        var db = dbGo.AddComponent<CharacterDatabase>();
        db.indexPath = Path.Combine(Application.streamingAssetsPath, "prism_asset_index.json");
        db.useIndexDiskCache = true;
        db.slimViewerEntries = true;
        db.LoadIndex();

        var headEntry = db.GetHeads("18").FirstOrDefault(e => e.containers != null && e.containers.Any(c => c.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)));
        var bodyEntry = db.GetDresses("18").FirstOrDefault(e =>
        {
            var t = (e.file ?? "") + " " + string.Join(" ", e.containers ?? new List<string>());
            return t.IndexOf("2220", StringComparison.OrdinalIgnoreCase) >= 0;
        }) ?? db.GetDresses("18").FirstOrDefault();

        report.AppendLine("head=" + (headEntry != null ? headEntry.BundleName : "<null>"));
        report.AppendLine("body=" + (bodyEntry != null ? bodyEntry.BundleName : "<null>"));

        if (headEntry != null)
        {
            var prefab = LoadPrefab(bm, headEntry);
            if (prefab != null)
            {
                var raw = UnityEngine.Object.Instantiate(prefab);
                raw.name = "RAW_HEAD";
                DumpHierarchy(report, "RAW_HEAD", raw.transform);
                DumpAllSmr(report, "RAW_HEAD", raw);
                UnityEngine.Object.DestroyImmediate(raw);
            }
        }

        if (headEntry != null && bodyEntry != null)
        {
            var loaderGo = new GameObject("Dump_CharacterLoader");
            var loader = loaderGo.AddComponent<CharacterLoader>();
            loader.LoadBody(bodyEntry);
            loader.LoadHead(headEntry);
            var model = loader.CurrentModel;
            report.AppendLine();
            report.AppendLine("==== ASSEMBLED ====");
            if (model != null)
            {
                DumpNamed(report, model.transform, "Head");
                DumpNamed(report, model.transform, "face_boneGp");
                DumpNamed(report, model.transform, "EYE_L");
                DumpNamed(report, model.transform, "EYE_R");
                DumpNamed(report, model.transform, "MOUTH");
                DumpNamed(report, model.transform, "CHIN");
                DumpAllSmr(report, "ASSEMBLED", model);
            }
            UnityEngine.Object.DestroyImmediate(loaderGo);
        }

        File.WriteAllText(OutputPath, report.ToString(), Encoding.UTF8);
        Debug.Log("[PrismFaceHierarchyDumper] wrote " + OutputPath);
    }

    static void DumpNamed(StringBuilder report, Transform root, string name)
    {
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            if (!t.name.Equals(name, StringComparison.OrdinalIgnoreCase) &&
                t.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0)
                continue;
            report.AppendLine($"NODE name={t.name} path={PathOf(t, root)} parent={(t.parent ? t.parent.name : "<null>")} localPos={V(t.localPosition)} localRot={Q(t.localRotation)} localScale={V(t.localScale)} worldPos={V(t.position)} worldRot={Q(t.rotation)} lossy={V(t.lossyScale)}");
        }
    }

    static void DumpHierarchy(StringBuilder report, string label, Transform root)
    {
        report.AppendLine();
        report.AppendLine("==== HIER " + label + " ====");
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
        {
            var n = t.name.ToLowerInvariant();
            if (!(n.Contains("face") || n.Contains("eye") || n.Contains("mouth") || n.Contains("chin") || n.Contains("head") || n.Contains("brow") || n.Contains("lash") || n.Contains("cheek")))
                continue;
            report.AppendLine($" {PathOf(t, root)} local={V(t.localPosition)} rot={Q(t.localRotation)} scale={V(t.localScale)} world={V(t.position)}");
        }
    }

    static void DumpAllSmr(StringBuilder report, string label, GameObject root)
    {
        report.AppendLine();
        report.AppendLine("==== SMR " + label + " ====");
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true).OrderBy(s => PathOf(s.transform, root.transform)))
        {
            var key = (smr.gameObject.name + " " + (smr.sharedMesh ? smr.sharedMesh.name : "")).ToLowerInvariant();
            if (!(key.Contains("face") || key.Contains("eye") || key.Contains("mouth") || key.Contains("brow") || key.Contains("lash") || key.Contains("cheek") || key.Contains("tooth") || key.Contains("tongue")))
                continue;
            report.AppendLine();
            report.AppendLine($"SMR {PathOf(smr.transform, root.transform)} mesh={(smr.sharedMesh ? smr.sharedMesh.name : "<null>")} enabled={smr.enabled} active={smr.gameObject.activeInHierarchy}");
            report.AppendLine($"  root={(smr.rootBone ? PathOf(smr.rootBone, root.transform) : "<null>")} rootWorld={(smr.rootBone ? V(smr.rootBone.position) : "-")}");
            report.AppendLine($"  bounds c={V(smr.bounds.center)} s={V(smr.bounds.size)} meshBounds c={(smr.sharedMesh ? V(smr.sharedMesh.bounds.center) : "-")}");
            var bones = smr.bones ?? Array.Empty<Transform>();
            var bps = smr.sharedMesh ? smr.sharedMesh.bindposes : Array.Empty<Matrix4x4>();
            report.AppendLine($"  bones={bones.Length} bindposes={bps.Length}");
            for (int i = 0; i < bones.Length; i++)
            {
                var b = bones[i];
                report.AppendLine($"   [{i}] {(b ? b.name : "<null>")} path={(b ? PathOf(b, root.transform) : "-")} world={(b ? V(b.position) : "-")} local={(b ? V(b.localPosition) : "-")}");
            }
        }
    }

    static GameObject LoadPrefab(BundleManager bm, CharacterDatabase.BundleEntry entry)
    {
        var bundle = bm.LoadWithDeps(entry.BundleName);
        if (bundle == null) return null;
        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
            {
                if (string.IsNullOrEmpty(c) || !c.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) continue;
                var go = bundle.LoadAsset<GameObject>(c) ?? bundle.LoadAsset<GameObject>(Path.GetFileNameWithoutExtension(c));
                if (go != null) return go;
            }
        }
        return bundle.LoadAllAssets<GameObject>().FirstOrDefault();
    }

    static string PathOf(Transform t, Transform root)
    {
        var parts = new List<string>();
        var cur = t;
        while (cur != null)
        {
            parts.Add(cur.name);
            if (cur == root) break;
            cur = cur.parent;
        }
        parts.Reverse();
        return string.Join("/", parts);
    }

    static string V(Vector3 v) => $"{v.x:F6},{v.y:F6},{v.z:F6}";
    static string Q(Quaternion q) => $"{q.x:F6},{q.y:F6},{q.z:F6},{q.w:F6}";
}
