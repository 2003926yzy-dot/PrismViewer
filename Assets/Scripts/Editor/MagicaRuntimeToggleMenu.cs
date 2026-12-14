using UnityEditor;
using UnityEngine;

public static class MagicaRuntimeToggleMenu
{
    const string PrefKey = "PrismViewer.EnableGameMagicaActivation";

    [InitializeOnLoadMethod]
    static void ApplyPref()
    {
        MagicaClothRuntimeActivator.EnableGameActivation = EditorPrefs.GetBool(PrefKey, false);
    }

    [MenuItem("Tools/Prism/Physics/Enable Magica Runtime Activation", false, 10)]
    static void EnableMagica()
    {
        EditorPrefs.SetBool(PrefKey, true);
        MagicaClothRuntimeActivator.EnableGameActivation = true;
        MagicaClothRuntimeActivator.PreferPreBuildOnly = true;
        Debug.Log("[Prism] Magica runtime activation ENABLED (PreBuild-only, no BuildAndRun storm).");
    }

    [MenuItem("Tools/Prism/Physics/Enable Magica Runtime Activation", true)]
    static bool EnableMagicaValidate() => !MagicaClothRuntimeActivator.EnableGameActivation;

    [MenuItem("Tools/Prism/Physics/Disable Magica Runtime Activation (Lightweight)", false, 11)]
    static void DisableMagica()
    {
        EditorPrefs.SetBool(PrefKey, false);
        MagicaClothRuntimeActivator.EnableGameActivation = false;
        Debug.Log("[Prism] Magica runtime activation DISABLED (spring-only, lighter).");
    }

    [MenuItem("Tools/Prism/Physics/Disable Magica Runtime Activation (Lightweight)", true)]
    static bool DisableMagicaValidate() => MagicaClothRuntimeActivator.EnableGameActivation;
}
