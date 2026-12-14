using UnityEditor;
using UnityEngine;

public static class PrismPerformanceMenus
{
    const string MagicaPref = "PrismViewer.EnableGameMagicaActivation";

    [MenuItem("Tools/Prism/Performance/Rebuild Asset Index Binary Cache", false, 0)]
    static void RebuildCache()
    {
        var db = Object.FindObjectOfType<CharacterDatabase>();
        if (db == null)
        {
            // Create temp host so we can run load/save without play mode.
            var go = new GameObject("__CharDB_CacheBuild");
            try
            {
                db = go.AddComponent<CharacterDatabase>();
                db.useIndexDiskCache = false;
                db.LoadIndex(); // parses JSON + writes cache
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
        else
        {
            db.RebuildIndexCache();
        }
        EditorUtility.DisplayDialog("Prism", "Asset index binary cache rebuild finished. Check Console for size/time.", "OK");
    }

    [MenuItem("Tools/Prism/Performance/Use Lightweight Preview Defaults", false, 1)]
    static void Lightweight()
    {
        EditorPrefs.SetBool(MagicaPref, false);
        MagicaClothRuntimeActivator.EnableGameActivation = false;
        MagicaClothRuntimeActivator.PreferPreBuildOnly = true;
        Debug.Log("[Prism] Lightweight defaults: Magica OFF, PreferPreBuildOnly ON, spring-only physics.");
    }

    [MenuItem("Tools/Prism/Performance/Use Magica When PreBuild Ready", false, 2)]
    static void MagicaPrebuild()
    {
        EditorPrefs.SetBool(MagicaPref, true);
        MagicaClothRuntimeActivator.EnableGameActivation = true;
        MagicaClothRuntimeActivator.PreferPreBuildOnly = true;
        Debug.Log("[Prism] Magica ON for PreBuild-ready cloths only (no BuildAndRun storm).");
    }

    [MenuItem("Tools/Prism/Performance/Allow Heavy Unity Scenes", false, 3)]
    static void AllowHeavyScenes()
    {
        CharacterLoader.AllowHeavyUnitySceneLoads = true;
        Debug.Log("[Prism] Heavy Unity .unity scene loads ENABLED. These can freeze the Editor.");
    }

    [MenuItem("Tools/Prism/Performance/Block Heavy Unity Scenes (Safe)", false, 4)]
    static void BlockHeavyScenes()
    {
        CharacterLoader.AllowHeavyUnitySceneLoads = false;
        Debug.Log("[Prism] Heavy Unity .unity scene loads BLOCKED (default).");
    }

}
