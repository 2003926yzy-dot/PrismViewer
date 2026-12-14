using System.IO;
using UnityEngine;

/// <summary>
/// Standalone player bootstrap: lightweight defaults + warm caches + windowed mode.
/// </summary>
public static class PrismPlayerBootstrap
{
    const int DefaultWindowWidth = 1600;
    const int DefaultWindowHeight = 900;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void OnBeforeSceneLoad()
    {
        // Export, bundle loading, and coroutine-based baking must keep advancing
        // when the viewer is unfocused or minimized.
        Application.runInBackground = true;
        Debug.Log("[PrismPlayer] Background execution enabled");
#if !UNITY_EDITOR
        // Restore game Magica cloth path. Keep PreBuild-only + stagger to avoid freezes.
        MagicaClothRuntimeActivator.EnableGameActivation = true;
        MagicaClothRuntimeActivator.PreferPreBuildOnly = true;
        MagicaClothRuntimeActivator.StaggerActivation = true;
        MagicaClothRuntimeActivator.ClothsPerFrame = 2;
        MagicaClothRuntimeActivator.EnableVerboseLogs = false;
        CharacterLoader.AllowHeavyUnitySceneLoads = false;
        // Keep the player on the visible preview shader path by default.
        // Original Anim2D3D shaders are still available from the UI toggle, but
        // several recovered variants are unsupported in this D3D11/URP viewer and
        // can make the model invisible while adding multi-second material work.
        ApplyWindowedMode();
#endif
        Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.None);

        var cache = Path.Combine(Application.streamingAssetsPath, "prism_asset_index.cache");
        if (File.Exists(cache))
            Debug.Log($"[PrismPlayer] index cache present: {cache} ({new FileInfo(cache).Length / (1024f * 1024f):0.0} MB)");
        else
            Debug.LogWarning($"[PrismPlayer] index cache missing at {cache}. First CharacterDatabase load will parse JSON and create cache.");

        var depBin = Path.Combine(Application.streamingAssetsPath, "PrismData", "prism_dep_map.json.bin");
        if (File.Exists(depBin))
            Debug.Log($"[PrismPlayer] dep map binary present: {new FileInfo(depBin).Length / (1024f * 1024f):0.0} MB");
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void OnAfterSceneLoad()
    {
#if !UNITY_EDITOR
        // Apply again after scene load in case PlayerPrefs/native restored fullscreen.
        ApplyWindowedMode();
#endif
        if (BundleManager.Instance != null)
        {
            BundleManager.Instance.BeginPreloadDepMap();
            // Fire-and-forget light prewarm of shared humanoid avatar (often used fallback).
            BundleManager.Instance.StartCoroutine(WarmSharedAvatarBundle());
        }
    }

    static System.Collections.IEnumerator WarmSharedAvatarBundle()
    {
        // Same hash CharacterLoader uses for New_animAvatar shared bundle.
        const string sharedAvatarBundle = "E5GFYKJQRKVYDZE7DCWSCUTHBU";
        for (var i = 0; i < 15; i++)
        {
            if (BundleManager.Instance == null) yield break;
            if (BundleManager.Instance.IsDepMapReady) break;
            yield return null;
        }
        if (BundleManager.Instance == null) yield break;
        yield return BundleManager.Instance.LoadOnlyAsync(sharedAvatarBundle, null);
    }

    static void ApplyWindowedMode()
    {
        // Diagnostic batch Players must never resize/create an interactive window.
        if (Application.isBatchMode) return;
        try
        {
            // FullScreenMode.Windowed = 3, resizable via PlayerSettings.resizableWindow.
            var w = DefaultWindowWidth;
            var h = DefaultWindowHeight;
            // Keep a sensible size on small screens.
            var sw = Display.main != null ? Display.main.systemWidth : Screen.currentResolution.width;
            var sh = Display.main != null ? Display.main.systemHeight : Screen.currentResolution.height;
            if (sw > 0 && sh > 0)
            {
                w = Mathf.Clamp(w, 1024, Mathf.Max(1024, sw - 80));
                h = Mathf.Clamp(h, 640, Mathf.Max(640, sh - 100));
            }

            Screen.fullScreenMode = FullScreenMode.Windowed;
            Screen.fullScreen = false;
            Screen.SetResolution(w, h, FullScreenMode.Windowed);
            Debug.Log($"[PrismPlayer] Windowed mode {w}x{h} (resizable)");
        }
        catch (System.Exception ex)
        {
            Debug.LogWarning("[PrismPlayer] Failed to apply windowed mode: " + ex.Message);
        }
    }
}
