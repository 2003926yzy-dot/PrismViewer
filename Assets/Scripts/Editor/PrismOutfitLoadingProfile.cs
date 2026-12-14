using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Opt-in, empty-scene, no-graphics Editor probe. Never opens a Player/window.
[InitializeOnLoad]
public static class PrismOutfitLoadingProfile
{
    const string Pending = "Prism.OutfitLoadingProfile.Pending";
    static PrismOutfitLoadingProfile() => EditorApplication.playModeStateChanged += OnMode;

    public static void Run()
    {
        SessionState.SetBool(Pending, true);
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EditorApplication.EnterPlaymode();
    }

    static void OnMode(PlayModeStateChange state)
    {
        if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Pending, false)) return;
        SessionState.SetBool(Pending, false);
        try
        {
            QualitySettings.vSyncCount = 0; Application.targetFrameRate = 60;
            var host = new GameObject("__OutfitLoadingProfile");
            host.AddComponent<BundleManager>(); host.AddComponent<CharacterDatabase>();
            host.AddComponent<CharacterLoader>(); host.AddComponent<AnimationPlayer>();
            var ui = host.AddComponent<ViewerUI>();
            ui.StartOutfitLoadingProfile();
        }
        catch (Exception ex) { Debug.LogException(ex); EditorApplication.Exit(1); }
    }
}
