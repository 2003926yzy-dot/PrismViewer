using System;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

/// <summary>
/// Two freeze sources after index load:
/// 1) URP spam: "Renderer at index N is missing for camera UICamera" every frame
/// 2) AB content spam: thousands of "The referenced script ... is missing!"
/// Both can lock the Editor Console / main thread.
/// Installs as early as possible and also clamps/disables bad game cameras.
/// </summary>
public static class PrismRuntimeGuard
{
    static bool _installed;
    static int _suppressedMissingScripts;
    static int _suppressedRendererSpam;
    static int _lastReportFrame = -999;
    static float _nextCameraSweep;
    static int _aggressiveFramesLeft;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void ResetStatics()
    {
        _installed = false;
        _suppressedMissingScripts = 0;
        _suppressedRendererSpam = 0;
        _lastReportFrame = -999;
        _nextCameraSweep = 0f;
        _aggressiveFramesLeft = 0;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void InstallEarly()
    {
        if (_installed) return;
        _installed = true;

        // Missing-script and URP fallback logs allocate stack traces and hammer the Console.
        Application.SetStackTraceLogType(LogType.Warning, StackTraceLogType.None);
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        Application.SetStackTraceLogType(LogType.Error, StackTraceLogType.None);
        Application.logMessageReceivedThreaded += OnLog;

        SceneManager.sceneLoaded += OnSceneLoaded;
        Camera.onPreCull += OnCameraPreCull;

        var host = new GameObject("__PrismRuntimeGuard");
        UnityEngine.Object.DontDestroyOnLoad(host);
        host.hideFlags = HideFlags.HideAndDontSave;
        host.AddComponent<Runner>();

        _aggressiveFramesLeft = 120; // ~2s of per-frame camera scrub after boot/scene load
        FixAndMuteBadCameras(forceDisableUiCameras: true);
        Debug.Log("[RuntimeGuard] Log noise filter + camera scrubber installed.");
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        _aggressiveFramesLeft = Math.Max(_aggressiveFramesLeft, 90);
        FixAndMuteBadCameras(forceDisableUiCameras: true);
    }

    static void OnCameraPreCull(Camera cam)
    {
        if (cam == null) return;
        // Cheap path: only touch known-bad / non-viewer cameras.
        if (IsGameUiOrOverlayCamera(cam))
        {
            MuteCamera(cam);
            return;
        }
        TryFixRendererIndex(cam);
    }

    static void OnLog(string condition, string stackTrace, LogType type)
    {
        if (string.IsNullOrEmpty(condition))
            return;

        // These two families are pure noise from incomplete AB reverse shells.
        if (condition.IndexOf("referenced script", StringComparison.OrdinalIgnoreCase) >= 0 ||
            condition.IndexOf("The referenced script", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            _suppressedMissingScripts++;
            // Swallow by not re-logging. (Handler can't cancel, but we strip stack via SetStackTraceLogType.
            // Actual cancellation requires ILogHandler wrap — installed below via Runner.Awake.)
            return;
        }

        if (condition.IndexOf("Renderer at", StringComparison.OrdinalIgnoreCase) >= 0 &&
            condition.IndexOf("is missing for camera", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            _suppressedRendererSpam++;
            _aggressiveFramesLeft = Math.Max(_aggressiveFramesLeft, 30);
            return;
        }
    }

    public static void FixAndMuteBadCameras(bool forceDisableUiCameras)
    {
        var cameras = UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Include, FindObjectsSortMode.None);
        var fixedRenderers = 0;
        var muted = 0;
        foreach (var cam in cameras)
        {
            if (cam == null) continue;

            if (forceDisableUiCameras && IsGameUiOrOverlayCamera(cam))
            {
                if (MuteCamera(cam))
                    muted++;
                continue;
            }

            // Never disable the viewer orbit / main camera.
            if (cam.GetComponent<OrbitCamera>() != null || cam.CompareTag("MainCamera"))
            {
                if (TryFixRendererIndex(cam))
                    fixedRenderers++;
                continue;
            }

            if (TryFixRendererIndex(cam))
                fixedRenderers++;
        }

        if (fixedRenderers > 0 || muted > 0)
            Debug.Log($"[RuntimeGuard] cameras fixed={fixedRenderers}, muted={muted}");
    }

    static bool IsGameUiOrOverlayCamera(Camera cam)
    {
        if (cam == null) return false;
        if (cam.GetComponent<OrbitCamera>() != null) return false;
        var n = cam.name ?? "";
        return n.IndexOf("UICamera", StringComparison.OrdinalIgnoreCase) >= 0 ||
               n.IndexOf("CaptureOverlay", StringComparison.OrdinalIgnoreCase) >= 0 ||
               n.IndexOf("UI Camera", StringComparison.OrdinalIgnoreCase) >= 0 ||
               n.Equals("UI", StringComparison.OrdinalIgnoreCase);
    }

    static bool MuteCamera(Camera cam)
    {
        if (cam == null) return false;
        var changed = false;
        if (cam.enabled) { cam.enabled = false; changed = true; }
        if (cam.gameObject.activeSelf)
        {
            cam.gameObject.SetActive(false);
            changed = true;
        }
        TryFixRendererIndex(cam);
        return changed;
    }

    static bool TryFixRendererIndex(Camera cam)
    {
        if (cam == null) return false;
        if (!cam.TryGetComponent<UniversalAdditionalCameraData>(out var data))
            return false;

        var field = typeof(UniversalAdditionalCameraData).GetField(
            "m_RendererIndex",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (field == null)
            return false;

        var current = (int)field.GetValue(data);
        if (current < 0)
            return false;

        var maxValid = GetRendererListCount() - 1;
        if (current <= maxValid && maxValid >= 0)
            return false;

        // Write field first so property access / render won't log again.
        field.SetValue(data, -1);
        try { data.SetRenderer(-1); } catch { /* ignore */ }
        return true;
    }

    static int GetRendererListCount()
    {
        var asset = UniversalRenderPipeline.asset;
        if (asset == null) return 0;
        var f = typeof(UniversalRenderPipelineAsset).GetField(
            "m_RendererDataList",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        if (f?.GetValue(asset) is Array arr)
            return arr.Length;
        return 1;
    }

    sealed class Runner : MonoBehaviour
    {
        ILogHandler _prev;
        FilteringLogHandler _filter;

        void Awake()
        {
            _prev = Debug.unityLogger.logHandler;
            _filter = new FilteringLogHandler(_prev);
            Debug.unityLogger.logHandler = _filter;
        }

        void OnDestroy()
        {
            if (_filter != null && Debug.unityLogger.logHandler == _filter)
                Debug.unityLogger.logHandler = _prev;
        }

        void Update()
        {
            if (_aggressiveFramesLeft > 0)
            {
                _aggressiveFramesLeft--;
                FixAndMuteBadCameras(forceDisableUiCameras: true);
            }
            else if (Time.unscaledTime >= _nextCameraSweep)
            {
                _nextCameraSweep = Time.unscaledTime + 2f;
                FixAndMuteBadCameras(forceDisableUiCameras: true);
            }

            // Occasional summary so we know noise is being eaten (not spam).
            if (Time.frameCount - _lastReportFrame > 600)
            {
                if (_suppressedMissingScripts > 0 || _suppressedRendererSpam > 0)
                {
                    Debug.Log(
                        $"[RuntimeGuard] suppressed missing-script≈{_suppressedMissingScripts}, " +
                        $"renderer-spam≈{_suppressedRendererSpam} (approx; filtered logs not counted twice)");
                    _suppressedMissingScripts = 0;
                    _suppressedRendererSpam = 0;
                }
                _lastReportFrame = Time.frameCount;
            }
        }
    }

    sealed class FilteringLogHandler : ILogHandler
    {
        readonly ILogHandler _inner;

        public FilteringLogHandler(ILogHandler inner) => _inner = inner;

        public void LogFormat(LogType logType, UnityEngine.Object context, string format, params object[] args)
        {
            var msg = format;
            try
            {
                if (args != null && args.Length > 0 && format != null && format.IndexOf('{') >= 0)
                    msg = string.Format(format, args);
            }
            catch { msg = format; }

            if (ShouldDrop(msg))
            {
                if (msg != null &&
                    msg.IndexOf("referenced script", StringComparison.OrdinalIgnoreCase) >= 0)
                    _suppressedMissingScripts++;
                else
                    _suppressedRendererSpam++;
                return;
            }

            _inner.LogFormat(logType, context, format, args);
        }

        public void LogException(Exception exception, UnityEngine.Object context)
        {
            // Keep real exceptions.
            _inner.LogException(exception, context);
        }

        static bool ShouldDrop(string msg)
        {
            if (string.IsNullOrEmpty(msg)) return false;
            if (msg.IndexOf("referenced script", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (msg.IndexOf("Renderer at", StringComparison.OrdinalIgnoreCase) >= 0 &&
                msg.IndexOf("is missing for camera", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            // Game content often logs these as Errors too.
            if (msg.IndexOf("is missing!", StringComparison.OrdinalIgnoreCase) >= 0 &&
                msg.IndexOf("script", StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            return false;
        }
    }
}
