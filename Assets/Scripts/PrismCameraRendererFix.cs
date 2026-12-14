using UnityEngine;

/// <summary>Deprecated: logic moved to PrismRuntimeGuard. Kept so existing references compile.</summary>
public static class PrismCameraRendererFix
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        PrismRuntimeGuard.FixAndMuteBadCameras(forceDisableUiCameras: true);
    }

    public static void FixAllCameras() => PrismRuntimeGuard.FixAndMuteBadCameras(forceDisableUiCameras: true);
    public static bool TryFixCamera(Camera cam)
    {
        PrismRuntimeGuard.FixAndMuteBadCameras(forceDisableUiCameras: false);
        return false;
    }
}
