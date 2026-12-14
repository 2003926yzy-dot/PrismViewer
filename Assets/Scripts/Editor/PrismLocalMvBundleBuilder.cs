using System;
using System.IO;
using UnityEditor;
using UnityEngine;

public static class PrismLocalMvBundleBuilder
{
    [MenuItem("Tools/Prism/Build Local MV Bundle")]
    static void BuildSelectedPrefab()
    {
        var prefab = Selection.activeObject as GameObject;
        var asset = AssetDatabase.GetAssetPath(prefab);
        if (prefab == null || !asset.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
        {
            EditorUtility.DisplayDialog("Local MV", "Select the authored MV prefab in the Project window.", "OK");
            return;
        }
        var destination = EditorUtility.SaveFilePanel("Build Local MV Bundle", "", prefab.name, "prismmv");
        if (string.IsNullOrEmpty(destination)) return;
        Build(asset, destination);
    }

    internal static void Build(string prefab, string destination)
    {
        const string filename = "performance.prismmv";
        var folder = Path.Combine(Path.GetTempPath(), "PrismLocalMvBuild-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var bundle = new AssetBundleBuild { assetBundleName = filename, assetNames = new[] { prefab } };
            if (BuildPipeline.BuildAssetBundles(folder, new[] { bundle },
                BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode,
                BuildTarget.StandaloneWindows64) == null)
                throw new InvalidOperationException("Unable to build the Windows MV AssetBundle.");
            File.Copy(Path.Combine(folder, filename), destination, overwrite: true);
            Debug.Log("[LocalMV] Built " + destination);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
