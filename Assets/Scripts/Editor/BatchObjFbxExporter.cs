using System.IO;
using UnityEditor;
using UnityEditor.Formats.Fbx.Exporter;
using UnityEngine;

public static class BatchObjFbxExporter
{
    const string DefaultObjPath = @"C:\Users\Akuuus\Desktop\exported_fbx\Scene_019_fuysos_unitypy.obj";
    const string DefaultFbxPath = @"C:\Users\Akuuus\Desktop\exported_fbx\Scene_019_fuysos_unitypy_imported.fbx";
    const string TempFolder = "Assets/TempImportedScene";
    const string TempObjPath = TempFolder + "/Scene_019_fuysos_unitypy.obj";

    public static void ExportScene019()
    {
        ExportObjToFbx(DefaultObjPath, DefaultFbxPath);
    }

    public static void ExportFromArgs()
    {
        var objPath = GetArg("-obj") ?? DefaultObjPath;
        var fbxPath = GetArg("-fbx") ?? DefaultFbxPath;
        ExportObjToFbx(objPath, fbxPath);
    }

    static void ExportObjToFbx(string objPath, string fbxPath)
    {
        Debug.Log($"[BatchObjFbxExporter] OBJ -> FBX start obj='{objPath}', fbx='{fbxPath}'");

        if (!File.Exists(objPath))
        {
            Debug.LogError($"[BatchObjFbxExporter] OBJ not found: {objPath}");
            EditorApplication.Exit(1);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fbxPath));

        if (!AssetDatabase.IsValidFolder(TempFolder))
            AssetDatabase.CreateFolder("Assets", "TempImportedScene");

        CopySidecarFiles(objPath);
        File.Copy(objPath, TempObjPath, true);
        AssetDatabase.ImportAsset(TempObjPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        var model = AssetDatabase.LoadAssetAtPath<GameObject>(TempObjPath);
        if (model == null)
        {
            Debug.LogError($"[BatchObjFbxExporter] Imported OBJ model is null: {TempObjPath}");
            EditorApplication.Exit(1);
            return;
        }

        var renderers = model.GetComponentsInChildren<Renderer>(true);
        var meshFilters = model.GetComponentsInChildren<MeshFilter>(true);
        var verts = 0;
        foreach (var mf in meshFilters)
        {
            var mesh = mf.sharedMesh;
            if (mesh != null)
                verts += mesh.vertexCount;
        }
        Debug.Log($"[BatchObjFbxExporter] Imported model renderers={renderers.Length}, meshFilters={meshFilters.Length}, vertices={verts}");

        var options = new ExportModelOptions
        {
            ExportFormat = ExportFormat.Binary,
            EmbedTextures = true
        };

        var result = ModelExporter.ExportObject(fbxPath, model, options);
        var exported = File.Exists(fbxPath);
        Debug.Log($"[BatchObjFbxExporter] Export result='{result}', exists={exported}, path={fbxPath}");

        if (!exported)
            EditorApplication.Exit(1);
        else
            EditorApplication.Exit(0);
    }

    static string GetArg(string name)
    {
        var args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, System.StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    static void CopySidecarFiles(string objPath)
    {
        var objFolder = Path.GetDirectoryName(objPath);
        if (string.IsNullOrEmpty(objFolder))
            return;

        var tempFullPath = Path.GetFullPath(TempFolder);
        Directory.CreateDirectory(tempFullPath);

        foreach (var mtlPath in Directory.GetFiles(objFolder, "*.mtl", SearchOption.TopDirectoryOnly))
            File.Copy(mtlPath, Path.Combine(tempFullPath, Path.GetFileName(mtlPath)), true);

        var textureFolder = Path.Combine(objFolder, Path.GetFileNameWithoutExtension(objPath) + "_Textures");
        if (!Directory.Exists(textureFolder))
            return;

        foreach (var file in Directory.GetFiles(textureFolder, "*.*", SearchOption.AllDirectories))
        {
            var relative = file.Substring(textureFolder.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var dest = Path.Combine(tempFullPath, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(dest));
            File.Copy(file, dest, true);
        }
    }
}
