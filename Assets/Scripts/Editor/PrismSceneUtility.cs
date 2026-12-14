using UnityEditor;
using UnityEditor.SceneManagement;

public static class PrismSceneUtility
{
    const string SampleScenePath = "Assets/Scenes/SampleScene.unity";

    [MenuItem("Tools/Prism/Open Prism SampleScene")]
    public static void OpenSampleScene()
    {
        if (EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
            EditorSceneManager.OpenScene(SampleScenePath);
    }
}
