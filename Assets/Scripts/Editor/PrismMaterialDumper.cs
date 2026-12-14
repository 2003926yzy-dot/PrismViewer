using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class PrismMaterialDumper
{
    private const string BundleRoot = @"F:\1bundle_sorted\01_unity_bundle_fixed";
    private const string OutputPath = @"C:\Users\Akuuus\Desktop\PrismViewer_logs\prism_material_dump.tsv";
    private const string TextureOutputPath = @"C:\Users\Akuuus\Desktop\PrismViewer_logs\prism_texture_dump.tsv";
    private static string MaterialTextureIndexOutputPath => PrismDataPaths.File("prism_material_texture_index.tsv");

    private static readonly string[] TargetMaterialNames =
    {
        "M_2219_18IMCF_dress_00_01",
        "M_2219_18IMCF_dress_00_02",
        "M_2219_18IMCF_skin_00",
        "M_2220_18ANIM_dress_00_01",
        "M_2220_18ANIM_dress_00_02",
        "M_2220_18ANIM_skin_00",
        "M_face_2219_18",
        "M_Ob_40080_Torso18IMCF_torso",
        "M_Ob_40080_Torso18IMCF_01",
        "M_Ob_40080_Torso18IMCF_01_d",
        "M_Ob_40080_Torso18IMCF_02",
        "M_Ob_40080_Torso18IMCF_02_d",
        "M_2164_18ANAK_dress_00_01",
        "M_2164_18ANAK_dress_00_02",
        "M_2164_18ANAK_dress_00_03_zbias",
        "M_2164_18ANAK_skin_00",
    };

    private static readonly string[] TargetTextureNames =
    {
        "Dress_0475_06CPWL_00_col_01",
        "Dress_0475_06CPWL_00_col_02",
        "Dress_2164_18ANAK_00_col_01",
        "Dress_2164_18ANAK_00_col_02",
        "Dress_2219_18IMCF_00_col_01",
        "Dress_2219_18IMCF_00_col_02",
        "Dress_2220_18ANIM_00_col_01",
        "Dress_2220_18ANIM_00_col_02",
    };

    [MenuItem("Tools/Prism/Dump Target Materials")]
    public static void DumpTargetMaterialsMenu() => DumpTargetMaterials();

    [MenuItem("Tools/Prism/Create Shader KeepAlive Materials")]
    public static void CreateShaderKeepAliveMaterialsMenu() => CreateShaderKeepAliveMaterials();

    [MenuItem("Tools/Prism/Dump Target Textures")]
    public static void DumpTargetTexturesMenu() => DumpTargetTextures();

    [MenuItem("Tools/Prism/Build Material Texture Index")]
    public static void BuildMaterialTextureIndexMenu() => BuildMaterialTextureIndex();

    public static void CreateShaderKeepAliveMaterialsBatch()
    {
        CreateShaderKeepAliveMaterials();
        EditorApplication.Exit(0);
    }

    public static void CreateShaderKeepAliveMaterials()
    {
        Directory.CreateDirectory("Assets/Resources");
        CreateKeepAliveMaterial("PrismToon", "Prism/Toon");
        CreateKeepAliveMaterial("PrismFace", "Prism/Face");
        CreateKeepAliveMaterial("PrismHair", "Prism/Hair");
        CreateKeepAliveMaterial("PrismEyeBall", "Prism/EyeBall");
        CreateKeepAliveMaterial("PrismViewerUnlit", "Prism/ViewerUnlit");
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[PrismMaterialDumper] Shader keep-alive materials created/updated.");
    }

    private static void CreateKeepAliveMaterial(string assetName, string shaderName)
    {
        var shader = Shader.Find(shaderName);
        if (shader == null)
            throw new InvalidOperationException("Shader not found: " + shaderName);

        var path = "Assets/Resources/" + assetName + ".mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material == null)
        {
            material = new Material(shader) { name = assetName };
            AssetDatabase.CreateAsset(material, path);
        }
        else
        {
            material.shader = shader;
            EditorUtility.SetDirty(material);
        }
    }

    public static void DumpTargetMaterialsBatch()
    {
        DumpTargetMaterials();
        EditorApplication.Exit(0);
    }

    public static void DumpTargetTexturesBatch()
    {
        DumpTargetTextures();
        EditorApplication.Exit(0);
    }

    public static void BuildMaterialTextureIndexBatch()
    {
        BuildMaterialTextureIndex();
        EditorApplication.Exit(0);
    }

    public static void BuildMaterialTextureIndex()
    {
        var catalogPath = PrismDataPaths.File("asset_catalog.txt");
        var depMapPath = PrismDataPaths.File("prism_dep_map.json");
        var textureHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var textureNamesByHash = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var materialHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var materialNames = new List<string>();

        foreach (var line in File.ReadLines(catalogPath))
        {
            if (string.IsNullOrEmpty(line))
                continue;

            var cols = line.Split('\t');
            if (cols.Length < 3)
                continue;

            if (cols[0].Equals("Texture2D", StringComparison.OrdinalIgnoreCase))
            {
                if (!textureHashes.ContainsKey(cols[1]))
                    textureHashes[cols[1]] = cols[2];
                if (!textureNamesByHash.TryGetValue(cols[2], out var names))
                {
                    names = new List<string>();
                    textureNamesByHash[cols[2]] = names;
                }
                names.Add(cols[1]);
            }
            else if (cols[0].Equals("Material", StringComparison.OrdinalIgnoreCase))
            {
                var clean = CleanMaterialName(cols[1]);
                if (!string.IsNullOrEmpty(clean))
                {
                    materialNames.Add(clean);
                    materialHashes[clean] = cols[2];
                }
            }
        }

        LoadFastTextureIndex(PrismDataPaths.File("prism_dress_col_texture_index.tsv"), textureHashes);
        LoadFastTextureIndex(PrismDataPaths.File("prism_acce_col_texture_index.tsv"), textureHashes);
        foreach (var pair in textureHashes)
        {
            if (!textureNamesByHash.TryGetValue(pair.Value, out var names))
            {
                names = new List<string>();
                textureNamesByHash[pair.Value] = names;
            }
            if (!names.Contains(pair.Key, StringComparer.OrdinalIgnoreCase))
                names.Add(pair.Key);
        }

        var depMap = LoadDepMap(depMapPath);

        var rows = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var material in materialNames)
        {
            AddFirstExisting(rows, textureHashes, material, "_MainTex", BuildMainTextureNames(material));
            AddFirstExisting(rows, textureHashes, material, "_BaseMap", BuildMainTextureNames(material));
            AddFirstExisting(rows, textureHashes, material, "_RimEffectTex", BuildEffectTextureNames(material, "Rmask"));
            AddFirstExisting(rows, textureHashes, material, "_SpecularMap", BuildEffectTextureNames(material, "SPmap", "Smask"));
            AddFirstExisting(rows, textureHashes, material, "_ShadeTex", BuildEffectTextureNames(material, "bs_b", "bss", "shade", "Shade"));
            AddFirstExisting(rows, textureHashes, material, "_BlendTex", BuildEffectTextureNames(material, "bs_b", "bsa", "bsb", "BS_b", "BSa", "BSb"));
            AddFirstExisting(rows, textureHashes, material, "_MaskTex", BuildEffectTextureNames(material, "Mask", "Smask"));
            AddFirstExisting(rows, textureHashes, material, "_EmissionMap", BuildEffectTextureNames(material, "Emask"));
            AddDependencyTextureRows(rows, material, materialHashes, depMap, textureNamesByHash);
        }

        var outputPath = MaterialTextureIndexOutputPath;
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
        var sb = new StringBuilder(rows.Count * 96);
        sb.AppendLine("material\tproperty\ttexture\thash");
        foreach (var row in rows.Values)
            sb.AppendLine(row);

        File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(true));
        Debug.Log($"[PrismMaterialDumper] wrote material texture index: {outputPath}, rows={rows.Count}, materials={materialNames.Count}, textures={textureHashes.Count}, depMaterials={depMap.Count}");
        AssetDatabase.Refresh();
    }

    private static void LoadFastTextureIndex(string path, Dictionary<string, string> textureHashes)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
            return;

        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrEmpty(line))
                continue;

            var cols = line.Split('\t');
            if (cols.Length < 3 || !cols[0].Equals("Texture2D", StringComparison.OrdinalIgnoreCase))
                continue;

            textureHashes[cols[1]] = cols[2];
        }
    }

    private static void AddFirstExisting(SortedDictionary<string, string> rows, Dictionary<string, string> textures, string material, string property, IEnumerable<string> candidates)
    {
        if (string.IsNullOrEmpty(material) || string.IsNullOrEmpty(property) || candidates == null)
            return;

        foreach (var texture in candidates)
        {
            if (string.IsNullOrEmpty(texture) || !textures.TryGetValue(texture, out var hash) || string.IsNullOrEmpty(hash))
                continue;

            var key = material + "\t" + property;
            rows[key] = material + "\t" + property + "\t" + texture + "\t" + hash;
            return;
        }
    }

    private static void AddDependencyTextureRows(
        SortedDictionary<string, string> rows,
        string material,
        Dictionary<string, string> materialHashes,
        Dictionary<string, List<string>> depMap,
        Dictionary<string, List<string>> textureNamesByHash)
    {
        if (string.IsNullOrEmpty(material) ||
            !materialHashes.TryGetValue(material, out var materialHash) ||
            string.IsNullOrEmpty(materialHash) ||
            !depMap.TryGetValue(materialHash, out var deps) ||
            deps == null || deps.Count == 0)
            return;

        var candidates = new List<(string name, string hash)>();
        foreach (var dep in deps)
        {
            if (string.IsNullOrEmpty(dep) || !textureNamesByHash.TryGetValue(dep, out var names))
                continue;

            foreach (var name in names)
            {
                if (!string.IsNullOrEmpty(name))
                    candidates.Add((name, dep));
            }
        }

        if (candidates.Count == 0)
            return;

        AddBestDependencyTexture(rows, material, "_MainTex", candidates, overwrite: false);
        AddBestDependencyTexture(rows, material, "_BaseMap", candidates, overwrite: false);
        AddBestDependencyTexture(rows, material, "_RimEffectTex", candidates, overwrite: true);
        AddBestDependencyTexture(rows, material, "_SpecularMap", candidates, overwrite: true);
        AddBestDependencyTexture(rows, material, "_ShadeTex", candidates, overwrite: true);
        AddBestDependencyTexture(rows, material, "_BlendTex", candidates, overwrite: true);
        AddBestDependencyTexture(rows, material, "_MaskTex", candidates, overwrite: true);
        AddBestDependencyTexture(rows, material, "_EmissionMap", candidates, overwrite: true);
        AddBestDependencyTexture(rows, material, "_BumpMap", candidates, overwrite: true);
        AddBestDependencyTexture(rows, material, "_NormalTex", candidates, overwrite: true);
    }

    private static void AddBestDependencyTexture(
        SortedDictionary<string, string> rows,
        string material,
        string property,
        List<(string name, string hash)> candidates,
        bool overwrite)
    {
        var key = material + "\t" + property;
        if (!overwrite && rows.ContainsKey(key))
            return;

        var materialKey = NormalizeKey(material);
        var propKey = NormalizeKey(property);
        var bestScore = int.MinValue;
        (string name, string hash) best = default;
        foreach (var candidate in candidates)
        {
            var score = ScoreDependencyTextureName(materialKey, propKey, candidate.name);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate;
            }
        }

        if (bestScore <= 0 || string.IsNullOrEmpty(best.name) || string.IsNullOrEmpty(best.hash))
            return;

        rows[key] = material + "\t" + property + "\t" + best.name + "\t" + best.hash;
    }

    private static int ScoreDependencyTextureName(string materialKey, string propKey, string textureName)
    {
        var texKey = NormalizeKey(textureName);
        if (string.IsNullOrEmpty(texKey))
            return -1000;

        var score = 0;
        if (TryExtractDressIdentity(materialKey, out var matDressId, out var matDressCode) &&
            TryExtractDressIdentity(texKey, out var texDressId, out var texDressCode))
        {
            if (matDressId == texDressId && string.Equals(matDressCode, texDressCode, StringComparison.OrdinalIgnoreCase))
                score += 120;
            else
                score -= 35; // Shared costume textures exist (e.g. 2220 uses 2219 masks), so penalize but do not reject.
        }

        var isMain = propKey.Contains("main") || propKey.Contains("base");
        var isRimEffect = propKey.Contains("rimeffect") || propKey.Contains("rimmask");
        var isRim = propKey.Contains("rim");
        var isSpec = propKey.Contains("spec");
        var isShade = propKey.Contains("shade") || propKey.Contains("shadow");
        var isBlend = propKey.Contains("blend");
        var isMask = propKey.Contains("mask");
        var isNormal = propKey.Contains("normal") || propKey.Contains("bump");
        var isEmission = propKey.Contains("emission");

        if (isMain)
        {
            if (texKey.Contains("col") || texKey.Contains("color")) score += 160;
            if (materialKey.Contains("skin") && texKey.Contains("bodyskin")) score += 220;
            if (materialKey.Contains("dress") && texKey.Contains("dress")) score += 80;
            if (materialKey.Contains("acce") && texKey.Contains("acce")) score += 80;
            if (texKey.Contains("mask") || texKey.Contains("rmask") || texKey.Contains("smask") ||
                texKey.Contains("rim") || texKey.Contains("shade") || texKey.Contains("spmap") ||
                texKey.Contains("bss") || texKey.Contains("bsa") || texKey.Contains("bsb"))
                score -= 300;
        }
        else if (isRimEffect)
        {
            if (texKey.Contains("rmask")) score += 240;
            if (texKey.Contains("rim")) score += 70;
            if (texKey.Contains("fo")) score -= 70;
            if (texKey.Contains("col")) score -= 120;
        }
        else if (isSpec)
        {
            if (texKey.Contains("spmap")) score += 260;
            if (texKey.Contains("spec")) score += 170;
            if (texKey.Contains("smask")) score += 90;
            if (texKey.Contains("rmask")) score -= 20;
            if (texKey.Contains("col")) score -= 130;
        }
        else if (isNormal)
        {
            if (texKey.Contains("normal") || texKey.Contains("nrm") || texKey.Contains("bump")) score += 220;
            if (texKey.Contains("col") || texKey.Contains("mask") || texKey.Contains("rim")) score -= 140;
        }
        else if (isShade)
        {
            if (texKey.Contains("shade") || texKey.Contains("shadow")) score += 190;
            if (texKey.Contains("bsb") || texKey.Contains("bs_b") || texKey.Contains("bss")) score += 130;
            if (texKey.Contains("col")) score -= 100;
        }
        else if (isBlend)
        {
            if (texKey.Contains("blend")) score += 160;
            if (texKey.Contains("bsa") || texKey.Contains("bsb") || texKey.Contains("bs_b") || texKey.Contains("bss")) score += 140;
            if (texKey.Contains("col")) score -= 100;
        }
        else if (isMask || isRim)
        {
            if (texKey.Contains("smask")) score += 170;
            if (texKey.Contains("rmask")) score += 150;
            if (texKey.Contains("mask")) score += 120;
            if (texKey.Contains("col")) score -= 120;
        }
        else if (isEmission)
        {
            if (texKey.Contains("emask") || texKey.Contains("emission") || texKey.Contains("emit")) score += 180;
            if (texKey.Contains("col")) score -= 80;
        }
        else
        {
            return -1000;
        }

        return score;
    }

    private static List<string> BuildMainTextureNames(string materialName)
    {
        var result = new List<string>();
        AddMainTextureNames(materialName, result.Add);
        return result;
    }

    private static List<string> BuildEffectTextureNames(string materialName, params string[] suffixes)
    {
        var result = new List<string>();
        AddEffectTextureNames(materialName, result.Add, suffixes);
        return result;
    }

    private static void AddMainTextureNames(string materialName, Action<string> add)
    {
        var parts = CleanMaterialName(materialName).Split('_');
        if (parts.Length >= 6 && parts[0].Equals("M", StringComparison.OrdinalIgnoreCase) && parts[3].Equals("dress", StringComparison.OrdinalIgnoreCase))
            AddDressColorCandidates(parts[1], parts[2], parts[4], parts[5], add);
        if (parts.Length == 5 && parts[0].Equals("M", StringComparison.OrdinalIgnoreCase) && parts[3].Equals("dress", StringComparison.OrdinalIgnoreCase))
            AddDressColorCandidates(parts[1], parts[2], parts[4], null, add);
        if (parts.Length >= 5 && parts[0].Equals("M", StringComparison.OrdinalIgnoreCase) && parts[1].Equals("Dress", StringComparison.OrdinalIgnoreCase))
            AddDressColorCandidates(parts[2], parts[3], parts[4], parts.Length >= 6 ? parts[5] : null, add);
        if (parts.Length >= 5 && parts[0].Equals("m", StringComparison.OrdinalIgnoreCase) && parts[1].Equals("dress", StringComparison.OrdinalIgnoreCase))
            AddDressColorCandidates(parts[2], parts[3], parts.Length >= 5 ? parts[4] : "00", parts.Length >= 6 ? parts[5] : null, add);
        if (parts.Length == 5 && parts[0].Equals("M", StringComparison.OrdinalIgnoreCase) && parts[3].Equals("skin", StringComparison.OrdinalIgnoreCase))
        {
            var characterPrefix = parts[2].Length >= 2 ? parts[2].Substring(0, 2) : "";
            add($"{characterPrefix}_bodyskin_{parts[1]}_col");
            add($"Skin_{parts[1]}_{parts[2]}_{parts[4]}_col");
            add($"Body_{parts[1]}_{parts[2]}_{parts[4]}_col");
            add($"Dress_{parts[1]}_{parts[2]}_{parts[4]}_skin_col");
        }
        if (parts.Length >= 5 && parts[0].Equals("M", StringComparison.OrdinalIgnoreCase) && parts[1].Equals("Acce", StringComparison.OrdinalIgnoreCase))
        {
            var textureName = $"Acce_{parts[2]}_{parts[3]}_{parts[4]}_col";
            if (parts.Length >= 6 && !parts[5].Equals("zbias", StringComparison.OrdinalIgnoreCase))
                textureName += "_" + parts[5];
            add(textureName);
        }
    }

    private static void AddEffectTextureNames(string materialName, Action<string> add, params string[] suffixes)
    {
        var parts = CleanMaterialName(materialName).Split('_');
        if (parts.Length < 5 || suffixes == null)
            return;

        if (parts[0].Equals("M", StringComparison.OrdinalIgnoreCase) && parts[3].Equals("dress", StringComparison.OrdinalIgnoreCase))
        {
            var baseName = $"Dress_{parts[1]}_{parts[2].ToUpperInvariant()}_{parts[4]}";
            var variant = parts.Length >= 6 && !parts[5].Equals("zbias", StringComparison.OrdinalIgnoreCase) ? parts[5] : null;
            AddSuffixed(baseName, variant, add, suffixes);
        }

        if (parts[0].Equals("M", StringComparison.OrdinalIgnoreCase) && parts[1].Equals("Acce", StringComparison.OrdinalIgnoreCase))
        {
            var baseName = $"Acce_{parts[2]}_{parts[3].ToUpperInvariant()}_{parts[4]}";
            var variant = parts.Length >= 6 && !parts[5].Equals("zbias", StringComparison.OrdinalIgnoreCase) ? parts[5] : null;
            AddSuffixed(baseName, variant, add, suffixes);
        }
    }

    private static void AddDressColorCandidates(string dressId, string code, string slot, string variant, Action<string> add)
    {
        if (string.IsNullOrEmpty(dressId) || string.IsNullOrEmpty(code) || string.IsNullOrEmpty(slot) || add == null)
            return;

        var normalizedCode = code.ToUpperInvariant();
        void AddCaseVariants(string suffix)
        {
            add($"Dress_{dressId}_{normalizedCode}_{slot}_col{suffix}");
            add($"Dress_{dressId}_{code}_{slot}_col{suffix}");
            add($"dress_{dressId}_{code.ToLowerInvariant()}_{slot}_col{suffix}");
        }

        if (!string.IsNullOrEmpty(variant) && !variant.Equals("zbias", StringComparison.OrdinalIgnoreCase))
        {
            AddCaseVariants("_" + variant);
            return;
        }

        AddCaseVariants("");
        AddCaseVariants("_01");
        AddCaseVariants("_02");
        AddCaseVariants("_03");
    }

    private static void AddSuffixed(string baseName, string variant, Action<string> add, params string[] suffixes)
    {
        foreach (var suffix in suffixes)
        {
            add($"{baseName}_{suffix}");
            if (!string.IsNullOrEmpty(variant))
                add($"{baseName}_{suffix}_{variant}");
        }
    }

    private static string NormalizeKey(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "";

        value = Path.GetFileNameWithoutExtension(value).ToLowerInvariant();
        value = value.Replace("(instance)", "").Replace("(clone)", "");
        if (value.StartsWith("m_")) value = value.Substring(2);
        if (value.StartsWith("t_")) value = value.Substring(2);

        var chars = new char[value.Length];
        var count = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                chars[count++] = c;
        }
        return new string(chars, 0, count);
    }

    private static bool TryExtractDressIdentity(string key, out string dressId, out string code)
    {
        dressId = null;
        code = null;
        if (string.IsNullOrEmpty(key))
            return false;

        var m = System.Text.RegularExpressions.Regex.Match(
            key,
            @"(?:^|[^0-9a-z])(?:m)?(?:dress)?([0-9]{4})([0-9]{2}[a-z0-9]{4})(?:[^0-9a-z]|$)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            m = System.Text.RegularExpressions.Regex.Match(
                key,
                @"dress([0-9]{4})([0-9]{2}[a-z0-9]{4})",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }
        if (!m.Success)
        {
            m = System.Text.RegularExpressions.Regex.Match(
                key,
                @"([0-9]{4})([0-9]{2}[a-z0-9]{4})",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        if (!m.Success)
            return false;

        dressId = m.Groups[1].Value;
        code = m.Groups[2].Value.ToUpperInvariant();
        return true;
    }

    public static void DumpTargetTextures()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TextureOutputPath));
        var catalogPath = PrismDataPaths.File("asset_catalog.txt");
        var catalog = LoadCatalog(catalogPath);
        var loaded = new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder(16 * 1024);
        sb.AppendLine("texture\tbundle\tloaded_name\twidth\theight\tavg_rgb");

        foreach (var textureName in TargetTextureNames)
        {
            if (!catalog.TryGetValue("Texture2D\t" + textureName, out var hash))
            {
                sb.AppendLine($"{textureName}\t-\tmissing\t0\t0\t-");
                continue;
            }

            var bundle = LoadBundle(hash, loaded);
            var tex = bundle != null ? FindTexture(bundle, textureName) : null;
            if (tex == null)
            {
                sb.AppendLine($"{textureName}\t{hash}\tmissing\t0\t0\t-");
                continue;
            }

            sb.AppendLine($"{textureName}\t{hash}\t{tex.name}\t{tex.width}\t{tex.height}\t{AverageColor(tex)}");
        }

        foreach (var bundle in loaded.Values)
        {
            try { bundle.Unload(false); } catch { }
        }

        File.WriteAllText(TextureOutputPath, sb.ToString(), new UTF8Encoding(true));
        Debug.Log("[PrismMaterialDumper] wrote " + TextureOutputPath);
        AssetDatabase.Refresh();
    }

    public static void DumpTargetMaterials()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(OutputPath));
        var catalogPath = PrismDataPaths.File("asset_catalog.txt");
        var depMapPath = PrismDataPaths.File("prism_dep_map.json");
        var catalog = LoadCatalog(catalogPath);
        var deps = LoadDepMap(depMapPath);
        var loaded = new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder(64 * 1024);
        sb.AppendLine("material\tbundle\tshader\tkind\tname\tvalue\textra");

        foreach (var materialName in TargetMaterialNames)
        {
            if (!catalog.TryGetValue("Material\t" + materialName, out var materialHash))
            {
                sb.AppendLine($"{materialName}\t-\t-\tmissing\tcatalog\t-\t-");
                continue;
            }

            LoadBundleWithDeps(materialHash, deps, loaded);
            var bundle = LoadBundle(materialHash, loaded);
            if (bundle == null)
            {
                sb.AppendLine($"{materialName}\t{materialHash}\t-\tmissing\tbundle\t-\t-");
                continue;
            }

            var material = bundle.LoadAsset<Material>(materialName);
            if (material == null)
                material = bundle.LoadAllAssets<Material>().FirstOrDefault(x => x != null && Clean(x.name).Equals(materialName, StringComparison.OrdinalIgnoreCase));
            if (material == null)
            {
                sb.AppendLine($"{materialName}\t{materialHash}\t-\tmissing\tasset\t-\t-");
                continue;
            }

            DumpMaterial(material, materialHash, sb);
        }

        foreach (var bundle in loaded.Values)
        {
            try { bundle.Unload(false); } catch { }
        }

        File.WriteAllText(OutputPath, sb.ToString(), new UTF8Encoding(true));
        Debug.Log("[PrismMaterialDumper] wrote " + OutputPath);
        AssetDatabase.Refresh();
    }

    private static void DumpMaterial(Material material, string hash, StringBuilder sb)
    {
        var shader = material.shader;
        var shaderName = shader != null ? shader.name : "NULL";
        sb.AppendLine($"{material.name}\t{hash}\t{shaderName}\tmaterial\trenderQueue\t{material.renderQueue.ToString(CultureInfo.InvariantCulture)}\t-");
        if (shader == null)
            return;

        for (var i = 0; i < shader.GetPropertyCount(); i++)
        {
            var prop = shader.GetPropertyName(i);
            var type = shader.GetPropertyType(i);
            switch (type)
            {
                case ShaderPropertyType.Texture:
                {
                    var tex = material.GetTexture(prop);
                    var st = material.HasProperty(prop + "_ST") ? material.GetVector(prop + "_ST").ToString("F4") : "";
                    sb.AppendLine($"{material.name}\t{hash}\t{shaderName}\ttexture\t{prop}\t{(tex != null ? tex.name : "NULL")}\t{st}");
                    break;
                }
                case ShaderPropertyType.Color:
                    sb.AppendLine($"{material.name}\t{hash}\t{shaderName}\tcolor\t{prop}\t{ColorString(material.GetColor(prop))}\t-");
                    break;
                case ShaderPropertyType.Float:
                case ShaderPropertyType.Range:
                    sb.AppendLine($"{material.name}\t{hash}\t{shaderName}\tfloat\t{prop}\t{material.GetFloat(prop).ToString("G9", CultureInfo.InvariantCulture)}\t-");
                    break;
                case ShaderPropertyType.Vector:
                    sb.AppendLine($"{material.name}\t{hash}\t{shaderName}\tvector\t{prop}\t{material.GetVector(prop).ToString("F4")}\t-");
                    break;
            }
        }
    }

    private static Texture2D FindTexture(AssetBundle bundle, string textureName)
    {
        if (bundle == null || string.IsNullOrEmpty(textureName))
            return null;

        var wanted = NormalizeName(textureName);
        var tex = bundle.LoadAsset<Texture2D>(textureName);
        if (tex != null)
            return tex;

        foreach (var assetPath in bundle.GetAllAssetNames())
        {
            var file = Path.GetFileNameWithoutExtension(assetPath);
            if (!string.Equals(NormalizeName(file), wanted, StringComparison.OrdinalIgnoreCase))
                continue;
            tex = bundle.LoadAsset<Texture2D>(assetPath);
            if (tex != null)
                return tex;
        }

        return bundle.LoadAllAssets<Texture2D>()
            .FirstOrDefault(x => x != null && string.Equals(NormalizeName(x.name), wanted, StringComparison.OrdinalIgnoreCase));
    }

    private static string AverageColor(Texture2D tex)
    {
        var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
        var prev = RenderTexture.active;
        try
        {
            Graphics.Blit(tex, rt);
            RenderTexture.active = rt;
            var readable = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false, true);
            readable.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
            readable.Apply(false, false);
            var pixels = readable.GetPixels32();
            long r = 0, g = 0, b = 0, count = 0;
            foreach (var p in pixels)
            {
                if (p.a < 8) continue;
                r += p.r;
                g += p.g;
                b += p.b;
                count++;
            }
            UnityEngine.Object.DestroyImmediate(readable);
            if (count == 0) count = 1;
            return (r / (double)count / 255.0).ToString("F3", CultureInfo.InvariantCulture) + "," +
                   (g / (double)count / 255.0).ToString("F3", CultureInfo.InvariantCulture) + "," +
                   (b / (double)count / 255.0).ToString("F3", CultureInfo.InvariantCulture);
        }
        finally
        {
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
        }
    }

    private static Dictionary<string, string> LoadCatalog(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in File.ReadLines(path))
        {
            var cols = line.Split('\t');
            if (cols.Length >= 3)
                result[cols[0] + "\t" + Clean(cols[1])] = cols[2];
        }
        return result;
    }

    private static Dictionary<string, List<string>> LoadDepMap(string path)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path))
            return result;
        var json = File.ReadAllText(path);
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(json, "\"([A-Z0-9]{26})\"\\s*:\\s*\\[(.*?)\\]", System.Text.RegularExpressions.RegexOptions.Singleline))
        {
            var key = m.Groups[1].Value;
            var list = new List<string>();
            foreach (System.Text.RegularExpressions.Match d in System.Text.RegularExpressions.Regex.Matches(m.Groups[2].Value, "\"([A-Z0-9]{26})\""))
                list.Add(d.Groups[1].Value);
            result[key] = list;
        }
        return result;
    }

    private static void LoadBundleWithDeps(string hash, Dictionary<string, List<string>> deps, Dictionary<string, AssetBundle> loaded)
    {
        if (deps.TryGetValue(hash, out var list))
        {
            foreach (var dep in list)
                LoadBundleWithDeps(dep, deps, loaded);
        }
        LoadBundle(hash, loaded);
    }

    private static AssetBundle LoadBundle(string hash, Dictionary<string, AssetBundle> loaded)
    {
        if (loaded.TryGetValue(hash, out var existing))
            return existing;
        var path = Path.Combine(BundleRoot, hash);
        if (!File.Exists(path))
            return null;
        var bundle = AssetBundle.LoadFromFile(path);
        if (bundle != null)
            loaded[hash] = bundle;
        return bundle;
    }

    private static string Clean(string name)
    {
        return (name ?? "").Replace("(Instance)", "").Replace("(Clone)", "").Trim();
    }

    private static string CleanMaterialName(string name)
    {
        return Clean(name)
            .Replace("(instance)", "")
            .Replace("(clone)", "")
            .Replace("_Preview", "")
            .Replace("_preview", "")
            .Replace("_ViewerForced", "")
            .Replace("_viewerforced", "")
            .Trim();
    }

    private static string NormalizeName(string name)
    {
        return Path.GetFileNameWithoutExtension(name ?? "").Replace("_", "").Replace("-", "").ToLowerInvariant();
    }

    private static string ColorString(Color c)
    {
        return c.r.ToString("G6", CultureInfo.InvariantCulture) + "," +
               c.g.ToString("G6", CultureInfo.InvariantCulture) + "," +
               c.b.ToString("G6", CultureInfo.InvariantCulture) + "," +
               c.a.ToString("G6", CultureInfo.InvariantCulture);
    }
}
