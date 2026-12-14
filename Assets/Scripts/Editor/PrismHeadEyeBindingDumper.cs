using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class PrismHeadEyeBindingDumper
{
    const string OutputPath = @"C:\Users\Akuuus\Desktop\PrismViewer_logs\head_eye_binding_dump.txt";

    [MenuItem("Tools/Prism/Diagnostics/Dump Head Eye Binding")]
    public static void DumpMenu() => DumpHeadEyeBindingBatch();

    public static void DumpHeadEyeBindingBatch()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OutputPath) ?? ".");
        var report = new StringBuilder(1024 * 128);
        report.AppendLine("PRISM head eye binding dump");
        report.AppendLine("time=" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        report.AppendLine();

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

        var heads = db.GetHeads("18")
            .Where(e => e.containers != null && e.containers.Any(c => c.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var bodies = db.GetDresses("18")
            .Where(e => e.containers != null && e.containers.Any(c => c.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        report.AppendLine($"heads={heads.Count}, bodies={bodies.Count}");
        for (var i = 0; i < heads.Count; i++)
            report.AppendLine($"HEAD[{i}] bundle={heads[i].BundleName} containers={string.Join("|", heads[i].containers ?? new List<string>())}");
        for (var i = 0; i < Math.Min(12, bodies.Count); i++)
            report.AppendLine($"BODY[{i}] bundle={bodies[i].BundleName} containers={string.Join("|", bodies[i].containers ?? new List<string>())}");
        report.AppendLine();

        var headEntry = heads.FirstOrDefault();
        var bodyEntry = bodies.FirstOrDefault(e => EntryText(e).IndexOf("2220", StringComparison.OrdinalIgnoreCase) >= 0) ??
                        bodies.FirstOrDefault();

        report.AppendLine("selected head=" + DescribeEntry(headEntry));
        report.AppendLine("selected body=" + DescribeEntry(bodyEntry));
        report.AppendLine();

        if (headEntry != null)
        {
            var rawHeadPrefab = LoadFirstPrefab(bm, headEntry);
            if (rawHeadPrefab != null)
            {
                var rawHead = UnityEngine.Object.Instantiate(rawHeadPrefab);
                rawHead.name = "RAW_HEAD_PREFAB";
                DumpRenderers(report, "RAW_HEAD_PREFAB", rawHead);
                UnityEngine.Object.DestroyImmediate(rawHead);
            }
            else
            {
                report.AppendLine("RAW_HEAD_PREFAB: failed to load prefab");
            }
        }

        if (headEntry != null && bodyEntry != null)
        {
            var loaderGo = new GameObject("Dump_CharacterLoader");
            var loader = loaderGo.AddComponent<CharacterLoader>();
            loader.LoadBody(bodyEntry);
            loader.LoadHead(headEntry);
            DumpRenderers(report, "ASSEMBLED_VIEWER", loader.CurrentModel);
            UnityEngine.Object.DestroyImmediate(loaderGo);
        }

        File.WriteAllText(OutputPath, report.ToString(), Encoding.UTF8);
        Debug.Log("[PrismHeadEyeBindingDumper] wrote " + OutputPath);
    }

    static string DescribeEntry(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null) return "<null>";
        return $"bundle={entry.BundleName}, containers={string.Join("|", entry.containers ?? new List<string>())}";
    }

    static string EntryText(CharacterDatabase.BundleEntry entry)
    {
        if (entry == null) return "";
        var sb = new StringBuilder();
        sb.Append(entry.file).Append(' ');
        if (entry.containers != null)
            foreach (var c in entry.containers) sb.Append(c).Append(' ');
        if (entry.assets != null)
            foreach (var a in entry.assets) sb.Append(a?.name).Append(' ');
        return sb.ToString();
    }

    static GameObject LoadFirstPrefab(BundleManager bm, CharacterDatabase.BundleEntry entry)
    {
        if (bm == null || entry == null) return null;
        var bundle = bm.LoadWithDeps(entry.BundleName);
        if (bundle == null) return null;

        if (entry.containers != null)
        {
            foreach (var c in entry.containers)
            {
                if (string.IsNullOrEmpty(c) || !c.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
                    continue;
                var byContainer = bundle.LoadAsset<GameObject>(c);
                if (byContainer != null) return byContainer;
                var byName = bundle.LoadAsset<GameObject>(Path.GetFileNameWithoutExtension(c));
                if (byName != null) return byName;
            }
        }

        return bundle.LoadAllAssets<GameObject>().FirstOrDefault();
    }

    static void DumpRenderers(StringBuilder report, string label, GameObject root)
    {
        report.AppendLine();
        report.AppendLine("==== " + label + " ====");
        if (root == null)
        {
            report.AppendLine("<null root>");
            return;
        }

        var renderers = root.GetComponentsInChildren<Renderer>(true)
            .Where(IsEyeRelatedRenderer)
            .OrderBy(r => GetPath(r.transform, root.transform))
            .ToList();
        report.AppendLine("root=" + root.name + ", renderers=" + renderers.Count);

        foreach (var renderer in renderers)
        {
            var key = BuildKey(renderer);
            report.AppendLine();
            report.AppendLine($"RENDERER path={GetPath(renderer.transform, root.transform)}");
            report.AppendLine($"  type={renderer.GetType().Name}, active={renderer.gameObject.activeInHierarchy}, enabled={renderer.enabled}, key={key}");
            report.AppendLine($"  local pos={V(renderer.transform.localPosition)} rot={Q(renderer.transform.localRotation)} scale={V(renderer.transform.localScale)}");
            report.AppendLine($"  world pos={V(renderer.transform.position)} rot={Q(renderer.transform.rotation)} lossy={V(renderer.transform.lossyScale)}");
            report.AppendLine($"  bounds center={V(renderer.bounds.center)} size={V(renderer.bounds.size)}");

            var mats = renderer.sharedMaterials;
            if (mats != null)
            {
                for (var i = 0; i < mats.Length; i++)
                {
                    var mat = mats[i];
                    report.AppendLine($"  mat[{i}]={(mat ? mat.name : "<null>")} shader={(mat && mat.shader ? mat.shader.name : "<null>")} queue={(mat ? mat.renderQueue : -1)} main={Tex(mat, "_MainTex")}");
                    DumpMaterialProperties(report, mat, "    ");
                }
            }

            if (renderer is not SkinnedMeshRenderer smr)
                continue;

            report.AppendLine($"  mesh={(smr.sharedMesh ? smr.sharedMesh.name : "<null>")} verts={(smr.sharedMesh ? smr.sharedMesh.vertexCount : 0)} meshBounds center={(smr.sharedMesh ? V(smr.sharedMesh.bounds.center) : "-")} size={(smr.sharedMesh ? V(smr.sharedMesh.bounds.size) : "-")}");
            if (smr.sharedMesh)
                DumpMeshUvSummary(report, smr.sharedMesh);
            report.AppendLine($"  rootBone={(smr.rootBone ? GetPath(smr.rootBone, root.transform) : "<null>")}");
            if (smr.rootBone)
                report.AppendLine($"    rootBone local pos={V(smr.rootBone.localPosition)} rot={Q(smr.rootBone.localRotation)} scale={V(smr.rootBone.localScale)} world={V(smr.rootBone.position)}");

            var bones = smr.bones ?? Array.Empty<Transform>();
            report.AppendLine($"  bones={bones.Length}, bindposes={(smr.sharedMesh ? smr.sharedMesh.bindposes.Length : 0)}");
            for (var i = 0; i < bones.Length; i++)
            {
                var bone = bones[i];
                report.AppendLine($"    bone[{i}]={(bone ? bone.name : "<null>")} path={(bone ? GetPath(bone, root.transform) : "<null>")} local={V(bone ? bone.localPosition : Vector3.zero)} world={V(bone ? bone.position : Vector3.zero)}");
            }
        }
    }

    static bool IsEyeRelatedRenderer(Renderer renderer)
    {
        var key = BuildKey(renderer);
        if (key.Contains("eye_hole") || key.Contains("holeeye") || key.Contains("masktexture") || key.Contains("maskedrigid"))
            return false;
        return key.Contains("eye") || key.Contains("iris") || key.Contains("pupil") || key.Contains("brow") || key.Contains("lash");
    }

    static string BuildKey(Renderer renderer)
    {
        if (renderer == null) return "";
        var meshName = "";
        if (renderer is SkinnedMeshRenderer smr && smr.sharedMesh != null)
            meshName = smr.sharedMesh.name;
        else if (renderer.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
            meshName = mf.sharedMesh.name;
        var matNames = renderer.sharedMaterials != null
            ? string.Join(" ", renderer.sharedMaterials.Where(m => m != null).Select(m => m.name + " " + (m.shader ? m.shader.name : "")))
            : "";
        return (renderer.gameObject.name + " " + meshName + " " + matNames).ToLowerInvariant();
    }

    static string Tex(Material mat, string prop)
    {
        if (mat == null || !mat.HasProperty(prop)) return "-";
        var tex = mat.GetTexture(prop);
        return tex ? tex.name : "NULL";
    }

    static void DumpMaterialProperties(StringBuilder report, Material mat, string indent)
    {
        if (mat == null || mat.shader == null) return;
        var shader = mat.shader;
        try
        {
            for (var i = 0; i < shader.GetPropertyCount(); i++)
            {
                var name = shader.GetPropertyName(i);
                var type = shader.GetPropertyType(i);
                switch (type)
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        var tex = mat.GetTexture(name);
                        var scale = mat.GetTextureScale(name);
                        var offset = mat.GetTextureOffset(name);
                        report.AppendLine($"{indent}tex {name}={(tex ? tex.name : "NULL")} scale={scale.x:F4},{scale.y:F4} offset={offset.x:F4},{offset.y:F4}");
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Color:
                        report.AppendLine($"{indent}color {name}={C(mat.GetColor(name))}");
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Float:
                    case UnityEngine.Rendering.ShaderPropertyType.Range:
                        report.AppendLine($"{indent}float {name}={mat.GetFloat(name):F6}");
                        break;
                }
            }
        }
        catch (Exception ex)
        {
            report.AppendLine($"{indent}<material prop dump failed: {ex.Message}>");
        }
    }

    static void DumpMeshUvSummary(StringBuilder report, Mesh mesh)
    {
        if (mesh == null) return;
        var uv = mesh.uv;
        if (uv == null || uv.Length == 0)
        {
            report.AppendLine("  uv=<none>");
            return;
        }
        var min = uv[0];
        var max = uv[0];
        for (var i = 1; i < uv.Length; i++)
        {
            min = Vector2.Min(min, uv[i]);
            max = Vector2.Max(max, uv[i]);
        }
        report.AppendLine($"  uv min={min.x:F6},{min.y:F6} max={max.x:F6},{max.y:F6}");
    }

    static string GetPath(Transform t, Transform root)
    {
        if (t == null) return "<null>";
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
    static string C(Color c) => $"{c.r:F6},{c.g:F6},{c.b:F6},{c.a:F6}";
}
