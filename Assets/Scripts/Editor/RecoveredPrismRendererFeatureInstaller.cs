using System.Collections;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

[InitializeOnLoad]
public static class RecoveredPrismRendererFeatureInstaller
{
    private const string RendererAssetPath = "Assets/Settings/PC_Renderer.asset";

    static RecoveredPrismRendererFeatureInstaller()
    {
        EditorApplication.delayCall += EnsureInstalled;
    }

    [MenuItem("Tools/Prism/Rendering/Install Recovered PRISM Buffers")]
    public static void EnsureInstalled()
    {
        if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            return;

        var rendererData = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>(RendererAssetPath);
        if (rendererData == null)
        {
            Debug.LogWarning("[RecoveredPrism] Renderer asset not found: " + RendererAssetPath);
            return;
        }

        var list = GetRendererFeatureList(rendererData);
        if (list == null)
        {
            Debug.LogWarning("[RecoveredPrism] Could not access renderer feature list.");
            return;
        }

        foreach (var item in list)
            if (item is RecoveredPrismRendererFeature)
                return;

        var feature = ScriptableObject.CreateInstance<RecoveredPrismRendererFeature>();
        feature.name = "Recovered PRISM Character Buffers";
        AssetDatabase.AddObjectToAsset(feature, rendererData);
        list.Add(feature);
        EditorUtility.SetDirty(feature);
        EditorUtility.SetDirty(rendererData);
        AssetDatabase.SaveAssets();
        Debug.Log("[RecoveredPrism] Installed character buffer pass in " + RendererAssetPath);
    }

    private static IList GetRendererFeatureList(ScriptableRendererData rendererData)
    {
        var property = typeof(ScriptableRendererData).GetProperty(
            "rendererFeatures",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return property != null ? property.GetValue(rendererData) as IList : null;
    }
}
