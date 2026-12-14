using System;
using System.IO;
using UnityEngine;

public static class PrismDataPaths
{
    public const string RelativeDirectory = "PrismData";
    private static readonly string[] ManagedFileNames =
    {
        "prism_dep_map.json",
        "prism_icon_map.json",
        "prism_dress_col_texture_index.tsv",
        "prism_acce_col_texture_index.tsv",
        "prism_material_texture_index.tsv",
        "prism_costume_master_map.tsv",
        "asset_catalog.txt",
        "prism_character_body_params.tsv",
        "prism_character_skin_colors.tsv",
    };

#if UNITY_EDITOR
    [UnityEditor.InitializeOnLoadMethod]
    private static void MigrateLegacyDesktopFiles()
    {
        var legacyDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var targetDirectory = Path.Combine(Application.streamingAssetsPath, RelativeDirectory);
        var movedAny = false;

        foreach (var fileName in ManagedFileNames)
        {
            var sourcePath = Path.Combine(legacyDesktop, fileName);
            var targetPath = Path.Combine(targetDirectory, fileName);
            if (!System.IO.File.Exists(sourcePath) || System.IO.File.Exists(targetPath))
                continue;

            Directory.CreateDirectory(targetDirectory);
            System.IO.File.Move(sourcePath, targetPath);
            movedAny = true;
            Debug.Log($"[PrismData] 已迁移到工程内部: {fileName}");
        }

        if (movedAny)
            UnityEditor.AssetDatabase.Refresh();
    }
#endif

    public static string File(string fileName)
    {
        var internalPath = Path.Combine(Application.streamingAssetsPath, RelativeDirectory, fileName);
        if (System.IO.File.Exists(internalPath))
            return internalPath;

        var legacyDesktopPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            fileName);
        return System.IO.File.Exists(legacyDesktopPath) ? legacyDesktopPath : internalPath;
    }

    public static string Resolve(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;
        if (Path.IsPathRooted(path))
            return path;

        var internalPath = Path.GetFullPath(Path.Combine(Application.streamingAssetsPath, path));
        if (System.IO.File.Exists(internalPath))
            return internalPath;

        var normalizedPath = path.Replace('\\', '/');
        return normalizedPath.StartsWith(RelativeDirectory + "/", StringComparison.OrdinalIgnoreCase)
            ? File(Path.GetFileName(path))
            : internalPath;
    }
}
